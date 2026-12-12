using System.Text;
using AgentNotes.Core.Sources;
using Tomlyn;

namespace AgentNotes.Core.Configuration;

internal static class AgentNotesMcpToml
{
    internal static T Deserialize<T>(string text, string label) where T : class
    {
        try
        {
            return SourceCatalog.FromText(text, TomlFormatReader<T>.SnakeCase, label).Load();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TomlException or ArgumentException)
        {
            throw new InvalidOperationException($"Invalid TOML ({label}): {ex.Message}", ex);
        }
    }

    internal static T DeserializeFile<T>(string path) where T : class
    {
        var fullPath = Path.GetFullPath(path.Trim());
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Config file not found: {fullPath}", fullPath);
        return Deserialize<T>(File.ReadAllText(fullPath, Encoding.UTF8), fullPath);
    }

    internal static T DeserializeEmbedded<T>(string resourceRelativePath) where T : class
    {
        if (!BundledAgentNotesContent.TryReadEmbeddedText(resourceRelativePath, out var text))
            throw new InvalidOperationException($"Embedded TOML is missing: {resourceRelativePath}");
        return Deserialize<T>(text, resourceRelativePath);
    }
}
