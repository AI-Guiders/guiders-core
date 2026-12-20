using System.Text;
using System.Text.Json;
using AgentNotes.Modeling;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

internal sealed record LoadedBundleProfile(
    IBundleValidator Validator,
    BundleProfileRules GraphRules,
    bool? AutoGitCommit);

/// <summary>
/// Locates OKF v0.3 bundle directories across classic <c>knowledge/</c> repositories,
/// standalone bundle directories (containing <c>profile.json</c> or OKF <c>index.md</c>),
/// and repository <c>research/</c> bundles, and loads declarative <c>profile.json</c> rules.
/// </summary>
internal static class OkfBundleLocator
{
    private const string ClassicKnowledgeSubdir = "knowledge";
    private const string ResearchSubdir = "research";

    public static string ResolveBundleDirectory(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        var fullRoot = Path.GetFullPath(rootPath.Trim());

        var classicKnowledge = Path.Combine(fullRoot, ClassicKnowledgeSubdir);
        if (Directory.Exists(classicKnowledge))
            return Path.GetFullPath(classicKnowledge);

        if (IsStandaloneBundleDirectory(fullRoot))
            return fullRoot;

        var researchCandidate = Path.Combine(fullRoot, ResearchSubdir);
        if (IsStandaloneBundleDirectory(researchCandidate))
            return Path.GetFullPath(researchCandidate);

        return Path.GetFullPath(classicKnowledge);
    }

    public static bool TryResolveStandaloneBundle(string rootPath, out string bundleDir)
    {
        bundleDir = "";
        if (string.IsNullOrWhiteSpace(rootPath))
            return false;

        var fullRoot = Path.GetFullPath(rootPath.Trim());
        if (Directory.Exists(Path.Combine(fullRoot, ClassicKnowledgeSubdir)))
            return false;

        if (IsStandaloneBundleDirectory(fullRoot))
        {
            bundleDir = fullRoot;
            return true;
        }

        var researchCandidate = Path.Combine(fullRoot, ResearchSubdir);
        if (IsStandaloneBundleDirectory(researchCandidate))
        {
            bundleDir = Path.GetFullPath(researchCandidate);
            return true;
        }

        return false;
    }

    public static bool IsStandaloneBundleDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return false;

        if (File.Exists(Path.Combine(directoryPath, "profile.json"))
            || File.Exists(Path.Combine(directoryPath, "profile.yaml"))
            || File.Exists(Path.Combine(directoryPath, "profile.yml")))
        {
            return true;
        }

        var indexPath = Path.Combine(directoryPath, "index.md");
        if (!File.Exists(indexPath))
            return false;

        try
        {
            using var reader = new StreamReader(indexPath, Encoding.UTF8);
            var firstLine = reader.ReadLine()?.Trim();
            if (!string.Equals(firstLine, "---", StringComparison.Ordinal))
                return false;

            for (var i = 0; i < 25; i++)
            {
                var line = reader.ReadLine();
                if (line is null)
                    break;
                var trimmed = line.Trim();
                if (string.Equals(trimmed, "---", StringComparison.Ordinal))
                    break;
                if (trimmed.StartsWith("okf_version:", StringComparison.Ordinal)
                    || trimmed.StartsWith("osn_profile:", StringComparison.Ordinal)
                    || trimmed.StartsWith("type: Index", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public static bool TryGetExplicitGitCommitMode(string bundleDir, out bool autoCommit)
    {
        autoCommit = false;
        var profileJsonPath = Path.Combine(bundleDir, "profile.json");
        if (!File.Exists(profileJsonPath))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(profileJsonPath, Encoding.UTF8));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("git_commit", out var prop))
            {
                if (prop.ValueKind == JsonValueKind.True)
                {
                    autoCommit = true;
                    return true;
                }
                if (prop.ValueKind == JsonValueKind.False)
                {
                    autoCommit = false;
                    return true;
                }
                if (prop.ValueKind == JsonValueKind.String)
                {
                    var mode = prop.GetString()?.Trim().ToLowerInvariant();
                    if (mode is "auto" or "inline" or "always")
                    {
                        autoCommit = true;
                        return true;
                    }
                    if (mode is "manual" or "none" or "false" or "off")
                    {
                        autoCommit = false;
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed optional git_commit property; validator handles structural profile loading.
        }

        return false;
    }

    public static LoadedBundleProfile LoadProfileForBundle(
        string bundleDir,
        IReadOnlyCollection<PreparedConcept> preparedConcepts,
        IBundleValidator defaultAtlasValidator)
    {
        var profileJsonPath = Path.Combine(bundleDir, "profile.json");
        if (!File.Exists(profileJsonPath))
        {
            return new LoadedBundleProfile(defaultAtlasValidator, BundleProfileRules.Default, AutoGitCommit: null);
        }

        string? profileName = null;
        var sortField = "sort";
        bool? autoGitCommit = null;
        var guards = new List<SortPurityGuard>();
        var declaredExtKeys = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(profileJsonPath, Encoding.UTF8));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("profile", out var pProp) && pProp.ValueKind == JsonValueKind.String)
                    profileName = pProp.GetString()?.Trim();
                else if (root.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String)
                    profileName = nProp.GetString()?.Trim();

                if (root.TryGetProperty("sort_field", out var sfProp) && sfProp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sfProp.GetString()))
                    sortField = sfProp.GetString()!.Trim();

                if (root.TryGetProperty("extension_keys", out var ekProp) && ekProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in ekProp.EnumerateArray())
                    {
                        if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                            declaredExtKeys.Add(el.GetString()!.Trim());
                    }
                }

                if (root.TryGetProperty("sort_purity_guards", out var guardsProp) && guardsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var gEl in guardsProp.EnumerateArray())
                    {
                        if (gEl.ValueKind != JsonValueKind.Object)
                            continue;
                        var srcSort = gEl.TryGetProperty("source_sort", out var ss) && ss.ValueKind == JsonValueKind.String
                            ? ss.GetString()?.Trim()
                            : null;
                        if (string.IsNullOrWhiteSpace(srcSort))
                            continue;

                        var forbidden = new List<string>();
                        if (gEl.TryGetProperty("forbidden_dependency_sorts", out var fds) && fds.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var fEl in fds.EnumerateArray())
                            {
                                if (fEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fEl.GetString()))
                                    forbidden.Add(fEl.GetString()!.Trim());
                            }
                        }

                        if (forbidden.Count > 0)
                        {
                            guards.Add(new SortPurityGuard(srcSort, SetModule.OfSeq(forbidden)));
                        }
                    }
                }

                if (TryGetExplicitGitCommitMode(bundleDir, out var gitAuto))
                    autoGitCommit = gitAuto;
            }
        }
        catch
        {
            return new LoadedBundleProfile(defaultAtlasValidator, BundleProfileRules.Default, AutoGitCommit: null);
        }

        var isAtlas = string.IsNullOrWhiteSpace(profileName)
            || string.Equals(profileName, "atlas", StringComparison.OrdinalIgnoreCase);

        if (isAtlas && guards.Count == 0 && declaredExtKeys.Count == 0)
        {
            return new LoadedBundleProfile(defaultAtlasValidator, BundleProfileRules.Default, autoGitCommit);
        }

        // Collect all active extension keys across the bundle if profile.json didn't enumerate an explicit closed list
        if (declaredExtKeys.Count == 0)
        {
            foreach (var p in preparedConcepts)
            {
                if (p.Data.Extensions is null)
                    continue;
                foreach (var key in p.Data.Extensions.Keys)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                        declaredExtKeys.Add(key);
                }
            }
            // Standard bundle index keys
            declaredExtKeys.Add("okf_version");
            declaredExtKeys.Add("osn_profile");
            declaredExtKeys.Add("language");
        }

        var okfProfile = KnowledgeProfile.Create(
            name: string.IsNullOrWhiteSpace(profileName) ? "custom" : profileName,
            extensionKeys: declaredExtKeys);
        var validator = new BundleValidator(profiles: [okfProfile]);

        var rules = new BundleProfileRules(
            profileName: string.IsNullOrWhiteSpace(profileName)
                ? FSharpOption<string>.None
                : FSharpOption<string>.Some(profileName),
            sortField: sortField,
            sortPurityGuards: ListModule.OfSeq(guards),
            enableAtlasContourCheck: isAtlas);

        return new LoadedBundleProfile(validator, rules, autoGitCommit);
    }
}
