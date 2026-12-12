using System.Text.Json;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

/// <summary>
/// Tag semantics for OKF concepts (KB ADR 026 / ADR 028): tags live in the frontmatter
/// <c>tags:</c> field (parsed via <c>SharpYaml</c> YAML 1.2 Core Schema).
/// Role tags (<c>#ssot</c>, <c>#playbook</c>, …) classify the concept; the rest are topic tags.
/// </summary>
public static partial class KnowledgeTags
{
    public const string RoleSsot = "ssot";
    public const string RoleResearch = "research";
    public const string RoleLiving = "living";
    public const string RolePlaybook = "playbook";
    public const string RoleAdr = "adr";
    public const string RoleNote = "note";
    public const string RoleTemplate = "template";
    public const string RoleReadme = "readme";
    public const string RoleKb = "kb";
    public const string RoleMap = "map";
    public const string RoleStatus = "status";

    private static readonly HashSet<string> RoleTags = new(StringComparer.OrdinalIgnoreCase)
    {
        RoleSsot, RoleResearch, RoleLiving, RolePlaybook, RoleAdr, RoleNote,
        RoleTemplate, RoleReadme, RoleKb, RoleMap, RoleStatus
    };

    /// <summary>
    /// Parses tags from the leading OKF frontmatter block via <see cref="ConceptFormatReader"/> (<c>SharpYaml</c>).
    /// Total: never throws for any input; returns an empty list when there is no frontmatter or no <c>tags:</c> key.
    /// </summary>
    public static IReadOnlyList<string> ParseTags(string? text)
    {
        if (!ConceptFormatReader.Default.TryReadFrontmatter(text, out var fm)
            || fm?.Tags is not { Count: > 0 } rawTags)
        {
            return [];
        }

        return NormalizeTags(rawTags);
    }

    public static bool IsRoleTag(string tag)
    {
        var t = NormalizeOne(tag);
        return t is not null && RoleTags.Contains(t);
    }

    public static IReadOnlyList<string> TopicTags(IEnumerable<string> tags) =>
        tags.Select(NormalizeOne).Where(t => t is not null && !RoleTags.Contains(t!)).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> RoleTagsOf(IEnumerable<string> tags) =>
        tags.Select(NormalizeOne).Where(t => t is not null && RoleTags.Contains(t!)).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> NormalizeTags(IEnumerable<string> raw) =>
        raw.Select(NormalizeOne).Where(t => t is not null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

    public static string? NormalizeOne(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var t = raw.Trim().TrimStart('#').Trim('\'', '"');
        if (t.Length == 0 || !char.IsAsciiLetter(t[0]))
        {
            return null;
        }

        return t.ToLowerInvariant();
    }

    public static string ToJson(object payload) =>
        JsonSerializer.Serialize(payload, AigJson.Indented);
}
