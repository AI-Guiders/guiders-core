using System.Security.Cryptography;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RoslynMcp.ServiceLayer;

internal static class AnalyzerShadowCopies
{
    private static readonly object Gate = new();
    private static readonly ShadowCopyAssemblyLoader Loader = new();
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "AIGuiders", "RoslynMcp", "analyzers",
        $"{Environment.ProcessId}-{Guid.NewGuid():N}");

    private static readonly MethodInfo OnAnalyzerReferenceAdded = typeof(Workspace).GetMethod(
        "OnAnalyzerReferenceAdded", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new MissingMethodException(nameof(Workspace), "OnAnalyzerReferenceAdded");

    private static readonly MethodInfo OnAnalyzerReferenceRemoved = typeof(Workspace).GetMethod(
        "OnAnalyzerReferenceRemoved", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new MissingMethodException(nameof(Workspace), "OnAnalyzerReferenceRemoved");

    /// <summary>
    /// Swaps every analyzer reference of the workspace for its shadow copy in memory only.
    /// Workspace.TryApplyChanges would persist the swap into the .csproj files (MSBuildWorkspace
    /// writes analyzer changes back to disk); the protected On* hooks update the solution state alone.
    /// </summary>
    public static void ShadowWorkspace(Workspace workspace)
    {
        Dictionary<string, string> directories = new(PathComparer());
        foreach (Project project in workspace.CurrentSolution.Projects)
        {
            foreach (AnalyzerReference reference in project.AnalyzerReferences.ToArray())
            {
                AnalyzerReference copy = ShadowCopyReference(reference, directories);
                if (ReferenceEquals(copy, reference))
                {
                    continue;
                }
                OnAnalyzerReferenceRemoved.Invoke(workspace, [project.Id, reference]);
                OnAnalyzerReferenceAdded.Invoke(workspace, [project.Id, copy]);
            }
        }
    }
    private static AnalyzerReference ShadowCopyReference(AnalyzerReference reference, Dictionary<string, string> directories)
    {
        if (reference is not AnalyzerFileReference file || !File.Exists(file.FullPath))
        {
            return reference;
        }
        string source = Path.GetFullPath(file.FullPath);
        string folder = Path.GetDirectoryName(source)!;
        if (!directories.TryGetValue(folder, out string? copiedFolder))
        {
            copiedFolder = CopyFolder(folder);
            directories.Add(folder, copiedFolder);
        }
        return new AnalyzerFileReference(Path.Combine(copiedFolder, Path.GetFileName(source)), Loader);
    }

    private static string CopyFolder(string sourceFolder)
    {
        lock (Gate)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                List<string> files = FilesUnder(sourceFolder);
                string staging = Path.Combine(Root, $".staging-{Guid.NewGuid():N}");
                Directory.CreateDirectory(staging);
                try
                {
                    using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    bool stable = true;
                    foreach (string source in files)
                    {
                        string relative = Path.GetRelativePath(sourceFolder, source);
                        byte[] relativeBytes = Encoding.UTF8.GetBytes(relative);
                        hash.AppendData(BitConverter.GetBytes(relativeBytes.Length));
                        hash.AppendData(relativeBytes);
                        stable &= CopyAndHash(source, Path.Combine(staging, relative), hash);
                    }
                    stable &= files.SequenceEqual(FilesUnder(sourceFolder), PathComparer());
                    if (!stable)
                    {
                        Directory.Delete(staging, recursive: true);
                        continue;
                    }
                    string key = Convert.ToHexString(hash.GetHashAndReset());
                    string copied = Path.Combine(Root, key);
                    if (Directory.Exists(copied))
                    {
                        Directory.Delete(staging, recursive: true);
                        return copied;
                    }
                    Directory.Move(staging, copied);
                    return copied;
                }
                catch
                {
                    if (Directory.Exists(staging))
                    {
                        Directory.Delete(staging, recursive: true);
                    }
                    throw;
                }
            }
        }
        throw new IOException($"Analyzer files under '{sourceFolder}' changed while they were being copied.");
    }

    private static List<string> FilesUnder(string root)
    {
        Stack<string> pending = new();
        List<string> files = [];
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push(path);
                    }
                }
                else
                {
                    files.Add(path);
                }
            }
        }
        files.Sort((left, right) => StringComparer.Ordinal.Compare(Path.GetRelativePath(root, left), Path.GetRelativePath(root, right)));
        return files;
    }

    private static bool CopyAndHash(string source, string destination, IncrementalHash hash)
    {
        FileInfo before = new(source);
        before.Refresh();
        long length = before.Length;
        DateTime written = before.LastWriteTimeUtc;
        hash.AppendData(BitConverter.GetBytes(length));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
            hash.AppendData(buffer, 0, read);
            copied += read;
        }
        before.Refresh();
        return copied == length && before.Length == length && before.LastWriteTimeUtc == written;
    }

    private static StringComparer PathComparer() => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed class ShadowCopyAssemblyLoader : IAnalyzerAssemblyLoader
    {
        private readonly object gate = new();
        private readonly Dictionary<string, ShadowCopyLoadContext> contexts = new(PathComparer());
        private readonly Dictionary<string, List<string>> dependencies = new(StringComparer.OrdinalIgnoreCase);

        public void AddDependencyLocation(string fullPath)
        {
            string path = Path.GetFullPath(fullPath);
            if (!File.Exists(path))
            {
                return;
            }
            string? name;
            try
            {
                name = AssemblyName.GetAssemblyName(path).Name;
            }
            catch (BadImageFormatException)
            {
                return;
            }
            if (name is null)
            {
                return;
            }
            lock (gate)
            {
                if (!dependencies.TryGetValue(name, out List<string>? paths))
                {
                    dependencies.Add(name, paths = []);
                }
                if (!paths.Contains(path, PathComparer()))
                {
                    paths.Add(path);
                }
            }
        }

        public Assembly LoadFromPath(string fullPath)
        {
            string path = Path.GetFullPath(fullPath);
            string directory = Path.GetDirectoryName(path)!;
            ShadowCopyLoadContext context;
            lock (gate)
            {
                if (!contexts.TryGetValue(directory, out context!))
                {
                    contexts.Add(directory, context = new ShadowCopyLoadContext(directory, this));
                }
            }
            return context.LoadFromAssemblyPath(path);
        }

        private Assembly? Resolve(ShadowCopyLoadContext context, string directory, AssemblyName name)
        {
            if (IsHostAssembly(name.Name))
            {
                return null;
            }
            string fileName = $"{name.Name}.dll";
            string adjacent = Path.Combine(directory, fileName);
            if (Matches(adjacent, name))
            {
                return context.LoadFromAssemblyPath(adjacent);
            }
            string[] candidates;
            lock (gate)
            {
                candidates = dependencies.GetValueOrDefault(name.Name ?? string.Empty)?.ToArray() ?? [];
            }
            foreach (string candidate in candidates)
            {
                if (Matches(candidate, name))
                {
                    return context.LoadFromAssemblyPath(candidate);
                }
            }
            return null;
        }

        private static bool Matches(string path, AssemblyName requested)
        {
            if (!File.Exists(path))
            {
                return false;
            }
            try
            {
                AssemblyName found = AssemblyName.GetAssemblyName(path);
                return string.Equals(found.Name, requested.Name, StringComparison.OrdinalIgnoreCase)
                    && (requested.Version is null || found.Version == requested.Version);
            }
            catch (BadImageFormatException)
            {
                return false;
            }
        }

        private static bool IsHostAssembly(string? name) =>
            name is not null && (string.Equals(name, typeof(Compilation).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, typeof(Workspace).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, typeof(CSharpCompilation).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase));

        private sealed class ShadowCopyLoadContext(string directory, ShadowCopyAssemblyLoader owner) : AssemblyLoadContext(isCollectible: false)
        {
            protected override Assembly? Load(AssemblyName assemblyName) => owner.Resolve(this, directory, assemblyName);
        }
    }
}
