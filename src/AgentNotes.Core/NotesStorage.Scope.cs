using System.Text;
using AgentNotes.Modeling;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

public sealed partial class NotesStorage
{
    /// <summary>
    /// Builds the scope alias map (KB ADR 028):
    /// 1) Reads <c>aliases:</c> and <c>scope:</c> from OKF <c>Project Card</c> frontmatter under <c>knowledge/work/projects/*/*/README.md</c> via <c>SharpYaml</c>.
    /// 2) Also merges any single-token alias lines (<c>alias =&gt; scope</c>) present in <c>workspace-scope-map.md</c> or an optional legacy <c>scope-alias-map.md</c>.
    /// </summary>
    private static IReadOnlyDictionary<string, string> LoadScopeAliasesMerged()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = ResolveKnowledgeRoot(null);
            var knowledgeDir = Path.Combine(root, KnowledgeDirName);
            MergeProjectCardScopeAliases(knowledgeDir, dict);

            var (workspaceRel, aliasRel) = ReadWorkspacePathsOrDefaults(root);
            if (!string.IsNullOrWhiteSpace(workspaceRel))
            {
                MergeScopeAliasFile(Path.Combine(knowledgeDir, workspaceRel.Replace('/', Path.DirectorySeparatorChar)), dict);
            }

            if (!string.IsNullOrWhiteSpace(aliasRel)
                && !string.Equals(aliasRel, workspaceRel, StringComparison.OrdinalIgnoreCase))
            {
                MergeScopeAliasFile(Path.Combine(knowledgeDir, aliasRel.Replace('/', Path.DirectorySeparatorChar)), dict);
            }
        }
        catch (ArgumentException)
        {
            // Knowledge root cannot be resolved — no alias file (e.g. misconfigured env in edge cases).
        }
        catch (IOException)
        {
        }

        return dict;
    }

    private static void MergeProjectCardScopeAliases(string knowledgeDir, IDictionary<string, string> sink)
    {
        var projectsRoot = Path.Combine(knowledgeDir, "work", "projects");
        if (!Directory.Exists(projectsRoot))
            return;

        IEnumerable<string> markdownFiles;
        try
        {
            markdownFiles = Directory.EnumerateFiles(projectsRoot, "*.md", SearchOption.AllDirectories);
        }
        catch
        {
            return;
        }

        var scopeCards = new List<(string Scope, string Project, IReadOnlyList<string> Aliases, bool IsScopeHub)>();

        foreach (var file in markdownFiles)
        {
            var rel = Path.GetRelativePath(projectsRoot, file).Replace('\\', '/');
            var segments = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2)
                continue;

            var dirScopeName = segments[0].Trim().ToLowerInvariant();
            if (dirScopeName.Length == 0 || dirScopeName.StartsWith('_'))
                continue;

            string text;
            try
            {
                text = File.ReadAllText(file, Encoding.UTF8);
            }
            catch
            {
                continue;
            }

            if (!ConceptFormatReader.Default.TryReadFrontmatter(text, out var fm) || fm is null)
                continue;

            var kind = ConceptKindModule.parse(fm.Type);
            var isProject = kind is not null && kind.Value is ConceptKind.Custom c
                && (string.Equals(c.Item, "Project", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.Item, "Project Card", StringComparison.OrdinalIgnoreCase));
            if (!isProject)
                continue;

            var atlas = AtlasProfile.FromDto(fm.GetExtension<AtlasProfileDto>());
            var scope = (atlas.ScopeOrNull ?? dirScopeName).Trim().ToLowerInvariant();
            if (scope.Length == 0)
                continue;

            var project = (atlas.ProjectOrNull ?? Path.GetFileNameWithoutExtension(file)).Trim().ToLowerInvariant();
            var aliases = atlas.AliasList;
            var hasParent = fm.Extensions is not null
                && fm.Extensions.TryGetValue("parent", out var parentVal)
                && parentVal is string ps
                && !string.IsNullOrWhiteSpace(ps);
            var isHub = !hasParent
                && string.Equals(project, scope, StringComparison.OrdinalIgnoreCase);

            scopeCards.Add((scope, project, aliases, isHub));
        }

        // Non-hub project cards first, then scope-hub cards so hub aliases (e.g. DTS, CP, PTL, HRV) win for scope resolution.
        foreach (var card in scopeCards.OrderBy(c => c.IsScopeHub ? 1 : 0))
        {
            foreach (var rawAlias in card.Aliases)
            {
                var alias = rawAlias?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(alias) && LooksLikeScopeAliasKey(alias))
                {
                    sink[alias] = card.Scope;
                }
            }
        }
    }

    private static void MergeScopeAliasFile(string path, IDictionary<string, string> sink)
    {
        if (!File.Exists(path))
            return;

        var text = File.ReadAllText(path, Encoding.UTF8);
        var doc = ConceptFormatReader.Default.Read(text);
        if (doc.FrontmatterBlock is not null)
        {
            text = ConceptFormatReader.Default.Write(doc.WithoutFrontmatter());
        }

        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var parsed = ParseScopeMapLine(line);
            if (parsed is null || !LooksLikeScopeAliasKey(parsed.Value.Item1))
                continue;

            var alias = parsed.Value.Item1.Trim().ToLowerInvariant();
            var canonical = parsed.Value.Item2.Trim().ToLowerInvariant();
            if (alias.Length != 0 && canonical.Length != 0)
                sink[alias] = canonical;
        }
    }

    /// <summary>Alias keys must be single tokens — not filesystem paths (<c>c:\...</c>). Workspace lines in a mis-placed alias file are ignored.</summary>
    private static bool LooksLikeScopeAliasKey(string key)
    {
        var t = key.Trim();
        if (t.Length == 0)
            return false;
        foreach (var c in t)
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
                continue;
            return false;
        }

        return true;
    }

    /// <summary>Normalize <paramref name="activeScope"/> for corpus recall (no workspace / hot sections).</summary>
    public static string NormalizeCorpusScope(string? activeScope)
    {
        if (string.IsNullOrWhiteSpace(activeScope))
            return "";
        return NormalizeScope(activeScope, LoadScopeAliasesMerged());
    }

    /// <summary>Maps legacy shorthand to canonical ids when defined in merged alias dictionary.</summary>
    private static string NormalizeScope(string scope, IReadOnlyDictionary<string, string> aliases)
    {
        var s = scope.Trim().ToLowerInvariant();
        return aliases.TryGetValue(s, out var mapped) ? mapped : s;
    }

    private static string ResolveScope(string? requestedScope, IReadOnlyDictionary<string, string> sections, string workspacePath, IReadOnlyDictionary<string, string> aliases)
    {
        // KB ADR 026 (M3): legacy hot-section fallbacks removed.
        // Chain: explicit active_scope/[SCOPE:] → machine-local workspace scope map → default.
        if (!string.IsNullOrWhiteSpace(requestedScope))
            return NormalizeScope(requestedScope, aliases);

        var mappedScope = TryResolveScopeFromWorkspaceMap(workspacePath, sections);
        if (!string.IsNullOrWhiteSpace(mappedScope))
            return NormalizeScope(mappedScope, aliases);

        return "door-to-singularity";
    }

    private static string? TryResolveScopeFromWorkspaceMap(string workspacePath, IReadOnlyDictionary<string, string> sections)
    {
        // Machine-local map under knowledge root is the single source of truth (KB ADR 026, M3).
        // Legacy hot-section maps (workspace-scope-map-v1 / scope-map-v1) are no longer read.
        var fromFile = TryLoadWorkspaceScopeMapFromWorkLocal();
        var mapContent = fromFile;

        if (string.IsNullOrWhiteSpace(mapContent))
            return null;

        var normalizedWorkspace = NormalizePathKey(workspacePath);
        var lines = mapContent.Replace("\r\n", "\n").Split('\n');
        string? bestScope = null;
        var bestKeyLength = -1;
        foreach (var line in lines)
        {
            var parsed = ParseScopeMapLine(line);
            if (parsed is null)
                continue;

            var (workspaceKey, scope) = parsed.Value;
            var normalizedKey = NormalizePathKey(workspaceKey);
            if (!IsPrefixPathMatch(normalizedWorkspace, normalizedKey))
                continue;

            if (normalizedKey.Length <= bestKeyLength)
                continue;

            bestKeyLength = normalizedKey.Length;
            bestScope = scope;
        }

        return bestScope;
    }

    /// <summary>Optional map lines (same format as hot section): TOML <c>[workspace]</c>, META JSON, or defaults. Overrides empty/missing hot sections when <see cref="ResolveKnowledgeRoot"/> succeeds.</summary>
    private static string? TryLoadWorkspaceScopeMapFromWorkLocal()
    {
        try
        {
            var root = ResolveKnowledgeRoot(null);
            var (workspaceRel, _) = ReadWorkspacePathsOrDefaults(root);
            var path = Path.Combine(root, KnowledgeDirName, workspaceRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                return null;
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static (string workspaceKey, string scope)? ParseScopeMapLine(string rawLine)
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#'))
            return null;

        if (line.StartsWith('-'))
            line = line[1..].Trim();

        var arrowParts = line.Split("=>", StringSplitOptions.TrimEntries);
        if (arrowParts.Length == 2)
            return (arrowParts[0], arrowParts[1].ToLowerInvariant());

        var colonParts = line.Split(':', 2, StringSplitOptions.TrimEntries);
        if (colonParts.Length == 2)
            return (colonParts[0], colonParts[1].ToLowerInvariant());

        var eqParts = line.Split('=', 2, StringSplitOptions.TrimEntries);
        if (eqParts.Length == 2)
            return (eqParts[0], eqParts[1].ToLowerInvariant());

        return null;
    }

    private static string NormalizePathKey(string path)
    {
        var trimmed = path.Trim();
        if (trimmed.Length == 0)
            return trimmed;

        // Rooted map keys / workspace paths: canonicalize so D:/ and D:\ match.
        if (Path.IsPathRooted(trimmed)
            || (trimmed.Length >= 2 && trimmed[1] == ':' && char.IsAsciiLetter(trimmed[0])))
        {
            try
            {
                return Path.GetFullPath(trimmed)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                // fall through to slash-normalize
            }
        }

        return trimmed.Replace('/', '\\').TrimEnd('\\');
    }

    private static string ResolveDtsDefaultSectionId(IReadOnlyDictionary<string, string> sections)
    {
        if (sections.ContainsKey("scope-door-to-singularity"))
            return "scope-door-to-singularity";
        if (sections.ContainsKey("scope-current-projects"))
            return "scope-current-projects";
        return "scope-door-to-singularity";
    }

    private static string ResolveScopeSectionId(string resolvedScope, IReadOnlyDictionary<string, string> sections, IReadOnlyDictionary<string, string> aliases)
    {
        if (string.IsNullOrWhiteSpace(resolvedScope))
            return ResolveDtsDefaultSectionId(sections);

        var normalizedScope = NormalizeScope(resolvedScope.Trim(), aliases);
        var genericScopeId = $"scope-{normalizedScope}";
        if (sections.ContainsKey(genericScopeId))
            return genericScopeId;

        if (normalizedScope == "door-to-singularity" && sections.ContainsKey("scope-current-projects"))
            return "scope-current-projects";

        return genericScopeId;
    }

    private static bool IsPrefixPathMatch(string workspacePath, string mapKeyPath)
    {
        if (string.Equals(workspacePath, mapKeyPath, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!workspacePath.StartsWith(mapKeyPath, StringComparison.OrdinalIgnoreCase))
            return false;

        return workspacePath.Length > mapKeyPath.Length && workspacePath[mapKeyPath.Length] == '\\';
    }
}
