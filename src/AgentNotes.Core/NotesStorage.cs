using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentNotes.Modeling;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

public sealed partial class NotesStorage
{
    private const string NotesDirName = ".cascade-ide";
    private const string NotesFileName = "agent-notes.md";
    private const string EnvNotesFile = "AGENT_NOTES_FILE";
    private const string RevisionsDirName = ".revisions";
    private const string KnowledgeDirName = "knowledge";

    private readonly object _sync = new();
    private readonly IConceptFormatReader _conceptReader;
    private readonly IBundleValidator _bundleValidator;

    public NotesStorage()
        : this(ConceptFormatReader.Default, CreateDefaultBundleValidator())
    {
    }

    public NotesStorage(IConceptFormatReader conceptReader)
        : this(conceptReader, CreateDefaultBundleValidator())
    {
    }

    public NotesStorage(IConceptFormatReader conceptReader, IBundleValidator bundleValidator)
    {
        _conceptReader = conceptReader ?? throw new ArgumentNullException(nameof(conceptReader));
        _bundleValidator = bundleValidator ?? throw new ArgumentNullException(nameof(bundleValidator));
    }

    private static BundleValidator CreateDefaultBundleValidator() =>
        new(profiles: [KnowledgeProfile.FromType<AtlasProfileDto>("atlas")]);
    private static readonly Regex SectionRegex = new(
        @"<!--\s*section:(?<id>[A-Za-z0-9._-]+)\s*-->\s*(?<content>.*?)\s*<!--\s*/section:\k<id>\s*-->",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex MemoryArchitectureManifestRegex = new(
        @"(?m)^\s*l0_manifest\s*:\s*(?<path>\S+)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// UTF-8 БЕЗ BOM. <c>Encoding.UTF8</c> при записи ставит BOM (EF BB BF), а BOM на первой строке
    /// делает её невидимой для анкорных правил (в т.ч. маркеров секций и <c>public-cut</c>).
    /// При чтении по-прежнему используется <c>Encoding.UTF8</c>: он BOM срезает, и это здесь нужно.
    /// </summary>
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Hot notes path: TOML primary root (<c>--config</c>); else <c>AGENT_NOTES_FILE</c>; else <c>workspace_path/.cascade-ide/agent-notes.md</c>.</summary>
    public string GetNotesPath(string workspacePath)
    {
        if (AgentNotesRuntime.TryGetPrimaryKnowledgeRoot(out var primaryRoot))
            return Path.Combine(primaryRoot, NotesFileName);

        var globalPath = Environment.GetEnvironmentVariable(EnvNotesFile);
        if (!string.IsNullOrWhiteSpace(globalPath))
            return Path.GetFullPath(globalPath.Trim());

        var root = Path.GetFullPath(workspacePath.Trim());
        if (File.Exists(root))
            root = Path.GetDirectoryName(root) ?? root;

        return Path.Combine(root, NotesDirName, NotesFileName);
    }

    /// <summary>Resolve knowledge root for reads: <c>knowledge_path</c>, <c>knowledge_root_id</c>, primary from TOML, or legacy inference.</summary>
    public static string ResolveKnowledgeRoot(string? knowledgePath, string? knowledgeRootId = null) =>
        KnowledgeRootResolution.ResolveForRead(knowledgePath, knowledgeRootId);

    /// <summary>Resolve knowledge root for writes (primary only when TOML is loaded).</summary>
    public static string ResolveKnowledgeRootForWrite(string? knowledgePath, string? knowledgeRootId = null) =>
        KnowledgeRootResolution.ResolveForWrite(knowledgePath, knowledgeRootId);

    /// <summary>Legacy fallback when tool omits both <c>knowledge_path</c> and <c>knowledge_root_id</c>.</summary>
    internal static string ResolveKnowledgeRootLegacy()
    {
        if (AgentNotesRuntime.TryGetPrimaryKnowledgeRoot(out var fromSettings))
            return fromSettings;

        var fromEnvNotes = Environment.GetEnvironmentVariable(EnvNotesFile);
        if (!string.IsNullOrWhiteSpace(fromEnvNotes))
        {
            var inferred = TryInferKnowledgeRootFromAgentNotesFilePath(fromEnvNotes.Trim());
            if (inferred is not null)
                return inferred;
        }

        throw new ArgumentException(
            "knowledge_path or knowledge_root_id is required when --config is not loaded and AGENT_NOTES_FILE is unset or does not lie under a directory tree that contains knowledge/.");
    }

    /// <summary>Walks parents from the notes file directory; returns the first directory that contains a <c>knowledge/</c> subfolder (agent-notes repo layout).</summary>
    internal static string? TryInferKnowledgeRootFromAgentNotesFilePath(string agentNotesFilePath)
    {
        var fullPath = Path.GetFullPath(agentNotesFilePath);
        var current = Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(Path.Combine(current, KnowledgeDirName)))
                return current;

            var parent = Directory.GetParent(current);
            current = parent?.FullName;
        }

        return null;
    }

    /// <summary>Validate relative path under knowledge/: no "..", no leading slash. Returns normalized relative path.</summary>
    private static string ValidateKnowledgeRelativePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("file_path is required.");
        if (!TryValidateKnowledgeRelativePath(filePath, out var normalized))
            throw new ArgumentException("file_path must be a relative path under knowledge/ (no '..', no absolute path).");
        return normalized;
    }

    /// <summary>Returns false if <paramref name="filePath"/> is empty, rooted, or contains <c>..</c>.</summary>
    private static bool TryValidateKnowledgeRelativePath(string filePath, out string normalized)
    {
        normalized = filePath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(normalized))
        {
            normalized = "";
            return false;
        }

        return true;
    }

    /// <summary>Workspace map paths: TOML <c>[workspace]</c> when <c>--config</c> loaded; else embedded defaults from AgentNotes.Core.</summary>
    private static (string WorkspaceScopeMapRelative, string ScopeAliasMapRelative) ReadWorkspacePathsOrDefaults(string knowledgeRoot)
    {
        if (AgentNotesRuntime.IsConfigured)
        {
            var ws = AgentNotesRuntime.Settings.Workspace;
            return (ws.ScopeMapRelative, ws.ScopeAliasMapRelative);
        }

        _ = knowledgeRoot;
        return McpResolvePathsDefaults.DefaultsPair;
    }

    internal static string ResolveBundleDir(string root) =>
        OkfBundleLocator.ResolveBundleDirectory(root);

    public string GetKnowledgeFilePath(string? knowledgePath, string filePath, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        return GetKnowledgeFilePathFromRoot(root, filePath);
    }

    private static string GetKnowledgeFilePathFromRoot(string root, string filePath)
    {
        var relative = ValidateKnowledgeRelativePath(filePath);
        return Path.Combine(ResolveBundleDir(root), relative);
    }

    public string ReadKnowledgeFile(
        string? knowledgePath,
        string filePath,
        int? firstLine1Based = null,
        int? maxLineCount = null,
        string? knowledgeRootId = null,
        string? section = null)
    {
        var fullPath = GetKnowledgeFilePath(knowledgePath, filePath, knowledgeRootId);
        if (!File.Exists(fullPath)) return "";
        var full = File.ReadAllText(fullPath, Encoding.UTF8);

        if (!string.IsNullOrWhiteSpace(section))
            return ReadKnowledgeSection(filePath, full, section.Trim());

        if (firstLine1Based is null && maxLineCount is null) return full;
        return SliceTextByLines(full, firstLine1Based ?? 1, maxLineCount);
    }

    private string ReadKnowledgeSection(string filePath, string full, string sectionKey)
    {
        var blocks = SectionMarkup.EnumerateCompleteBlocks(full);
        if (blocks.Count > 0)
        {
            var hit = blocks.FirstOrDefault(b => string.Equals(b.Id, sectionKey, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                return hit.Content;
        }

        var doc = _conceptReader.Read(full);
        var outline = doc.ExtractOutline();
        var headingIdx = -1;
        for (var i = 0; i < outline.Sections.Count; i++)
        {
            var h = outline.Sections[i];
            if (string.Equals(h.Id, sectionKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(h.Title, sectionKey, StringComparison.OrdinalIgnoreCase))
            {
                headingIdx = i;
                break;
            }
        }

        if (headingIdx >= 0)
        {
            var heading = outline.Sections[headingIdx];
            var nextHeading = outline.Sections
                .Skip(headingIdx + 1)
                .FirstOrDefault(s => s.Level <= heading.Level);
            var endLine = nextHeading is not null
                ? nextHeading.StartLine1Based - 1
                : SplitToLines(full).Length;
            return SliceTextByLines(full, heading.StartLine1Based, endLine - heading.StartLine1Based + 1).TrimEnd();
        }

        var available = blocks.Count > 0
            ? blocks.Select(b => b.Id).Distinct(StringComparer.Ordinal)
            : outline.Sections.Select(h => h.Id);
        throw new ArgumentException($"Section '{sectionKey}' not found in '{filePath}'. Available: {string.Join(", ", available)}");
    }

    /// <summary>
    /// Compact TOC for long KB files: section ids + short previews; prefers full <c>meta</c>/<c>summary</c> body when present.
    /// Returns JSON (not raw markdown dump). Missing file → <c>ok:false</c>.
    /// </summary>
    public string OutlineKnowledgeFile(string? knowledgePath, string filePath, int previewLines = 5, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        var normPath = filePath.Replace('\\', '/').TrimStart('/');
        var conceptId = ConceptId.TryParse(normPath, out var parsedCid) ? parsedCid.Value : null;

        if (!File.Exists(fullPath))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                mode = "outline",
                path = normPath,
                file_path = filePath,
                id = conceptId,
                error = "file_not_found",
                section_ids = Array.Empty<string>(),
                sections = Array.Empty<object>(),
            }, JsonNoNullsOptions);
        }

        var full = File.ReadAllText(fullPath, Encoding.UTF8);
        var previewCap = Math.Clamp(previewLines, 1, 40);

        object? frontmatterSummary = null;
        string? frontmatterError = null;
        ConceptDocument? okfDoc = null;
        try
        {
            okfDoc = _conceptReader.Read(full);
            if (okfDoc.Frontmatter is not null)
            {
                var fmMap = new Dictionary<string, object?>(StringComparer.Ordinal);
                static void PutIfNonNull(Dictionary<string, object?> map, string key, object? value)
                {
                    if (value is not null)
                        map[key] = value;
                }

                PutIfNonNull(fmMap, "type", okfDoc.Frontmatter.Type);
                PutIfNonNull(fmMap, "title", okfDoc.Frontmatter.Title);
                PutIfNonNull(fmMap, "description", okfDoc.Frontmatter.Description);
                PutIfNonNull(fmMap, "status", okfDoc.Frontmatter.Status);
                PutIfNonNull(fmMap, "superseded_by", okfDoc.Frontmatter.SupersededBy);
                PutIfNonNull(fmMap, "stale_after", okfDoc.Frontmatter.StaleAfter);
                PutIfNonNull(fmMap, "tags", okfDoc.Frontmatter.Tags);
                PutIfNonNull(fmMap, "trust", okfDoc.GetTrustTier().ToString());
                if (okfDoc.Frontmatter.Extensions is not null)
                {
                    foreach (var kv in okfDoc.Frontmatter.Extensions)
                    {
                        if (!fmMap.ContainsKey(kv.Key))
                            PutIfNonNull(fmMap, kv.Key, NormalizeYamlForJson(kv.Value));
                    }
                }
                frontmatterSummary = fmMap;
            }
        }
        catch (Exception ex)
        {
            frontmatterError = ex.Message;
        }

        var graphSummary = TryBuildConceptGraphSummary(knowledgeDir, filePath);

        var blocks = SectionMarkup.EnumerateCompleteBlocks(full);
        if (blocks.Count > 0)
        {
            var sectionIds = blocks.Select(b => b.Id).Distinct(StringComparer.Ordinal).ToArray();

            object? preferred = null;
            foreach (var preferId in new[] { "meta", "summary" })
            {
                var hit = blocks.FirstOrDefault(b => string.Equals(b.Id, preferId, StringComparison.Ordinal));
                if (hit is null)
                    continue;
                preferred = new { id = hit.Id, content = hit.Content };
                break;
            }

            var sections = blocks.Select(b =>
            {
                var lines = SplitToLines(b.Content);
                var preview = lines.Length == 0
                    ? ""
                    : string.Join("\n", lines, 0, Math.Min(previewCap, lines.Length));
                return new
                {
                    id = b.Id,
                    preview,
                    line_count = lines.Length,
                };
            }).ToArray();

            return JsonSerializer.Serialize(new
            {
                ok = true,
                mode = "outline",
                path = normPath,
                file_path = filePath,
                id = conceptId,
                frontmatter = frontmatterSummary,
                frontmatter_error = frontmatterError,
                section_ids = sectionIds,
                preferred,
                sections,
                has_section_markers = true,
                graph = graphSummary,
            }, JsonNoNullsOptions);
        }

        if (okfDoc is null)
        {
            return JsonSerializer.Serialize(new
            {
                ok = true,
                mode = "outline",
                path = normPath,
                file_path = filePath,
                id = conceptId,
                frontmatter = (object?)null,
                frontmatter_error = frontmatterError,
                section_ids = Array.Empty<string>(),
                preferred = (object?)null,
                sections = Array.Empty<object>(),
                has_section_markers = false,
                graph = graphSummary,
            }, JsonNoNullsOptions);
        }

        var outline = okfDoc.ExtractOutline();
        var headingSections = outline.Sections;
        var headingIds = headingSections.Select(h => h.Id).ToArray();
        var mdSections = headingSections.Select(h =>
        {
            var lines = SplitToLines(h.Preview);
            var preview = lines.Length == 0
                ? ""
                : string.Join("\n", lines, 0, Math.Min(previewCap, lines.Length));
            return new
            {
                id = h.Id,
                title = h.Title,
                level = h.Level,
                first_line = h.StartLine1Based,
                last_line = h.EndLine1Based,
                preview,
                line_count = Math.Max(1, h.EndLine1Based - h.StartLine1Based + 1),
            };
        }).ToArray();

        return JsonSerializer.Serialize(new
        {
            ok = true,
            mode = "outline",
            path = normPath,
            file_path = filePath,
            id = conceptId,
            frontmatter = frontmatterSummary,
            frontmatter_error = frontmatterError,
            section_ids = headingIds,
            preferred = frontmatterSummary,
            sections = mdSections,
            has_section_markers = false,
            graph = graphSummary,
        }, JsonNoNullsOptions);
    }

    internal static object? NormalizeYamlForJson(object? value)
    {
        if (value is null)
            return null;
        if (value is string or bool or int or long or double or float or decimal)
            return value;
        if (value is System.Collections.IDictionary dict)
        {
            var res = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in dict)
            {
                var k = entry.Key?.ToString();
                if (!string.IsNullOrWhiteSpace(k))
                    res[k] = NormalizeYamlForJson(entry.Value);
            }
            return res;
        }
        if (value is System.Collections.IEnumerable seq)
        {
            var list = new List<object?>();
            foreach (var item in seq)
                list.Add(NormalizeYamlForJson(item));
            return list;
        }
        return value.ToString();
    }

    /// <summary>Return a substring of <paramref name="text"/> by line numbers. <paramref name="firstLine1Based"/> is 1-based. <paramref name="maxLineCount"/>: null = to EOF, 0 = empty, N = at most N lines.</summary>
    internal static string SliceTextByLines(string text, int firstLine1Based, int? maxLineCount)
    {
        if (maxLineCount is 0) return "";
        var lines = SplitToLines(text);
        var start = Math.Max(0, firstLine1Based - 1);
        if (start >= lines.Length) return "";
        if (maxLineCount is int cap)
        {
            if (cap < 0) return "";
            var n = Math.Min(cap, lines.Length - start);
            if (n <= 0) return "";
            return string.Join("\n", lines, start, n);
        }
        return string.Join("\n", lines, start, lines.Length - start);
    }

    private static string[] SplitToLines(string text) =>
        text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);

    public string ListKnowledgeFiles(string? knowledgePath, string? subdir, string? knowledgeRootId = null) =>
        ListKnowledgeFiles(
            knowledgePath,
            subdir,
            knowledgeRootId,
            type: null,
            domain: null,
            world: null,
            contour: null,
            layer: null,
            scope: null,
            project: null,
            status: null,
            trust: null,
            epistemic: null,
            edgeKind: null,
            connectedTo: null,
            query: null,
            validate: false,
            includeWarnings: false,
            limit: 200);

    public string ListKnowledgeFiles(
        string? knowledgePath,
        string? subdir,
        string? knowledgeRootId,
        string? type = null,
        string? domain = null,
        string? world = null,
        string? contour = null,
        string? layer = null,
        string? scope = null,
        string? project = null,
        string? status = null,
        string? trust = null,
        string? epistemic = null,
        string? edgeKind = null,
        string? connectedTo = null,
        string? query = null,
        bool validate = false,
        bool includeWarnings = false,
        int limit = 200,
        IReadOnlyDictionary<string, string>? where = null,
        bool includeFields = false,
        JsonElement? whereJson = null,
        IReadOnlyList<string>? allowedRoots = null,
        bool conceptsOnly = false)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeRoot = ResolveBundleDir(root);
        var hubOnly = IsKnowledgeHubList(subdir);
        var searchDir = hubOnly || string.IsNullOrWhiteSpace(subdir)
            ? knowledgeRoot
            : Path.Combine(knowledgeRoot, ValidateKnowledgeRelativePath(subdir.Trim().Replace('\\', '/')));
        if (!Directory.Exists(searchDir))
            return JsonSerializer.Serialize(new { ok = true, path = searchDir, files = Array.Empty<object>(), total = 0, returned = 0 }, JsonNoNullsOptions);
        return ListTypedKnowledgeFiles(
            knowledgeRoot,
            searchDir,
            subdir,
            hubOnly,
            type,
            domain,
            world,
            contour,
            layer,
            scope,
            project,
            status,
            trust,
            epistemic,
            edgeKind,
            connectedTo,
            query,
            validate,
            includeWarnings,
            limit,
            where,
            includeFields,
            whereJson,
            allowedRoots,
            conceptsOnly);
    }

    /// <summary><c>subdir=.</c> = knowledge-root hub files only (no recursive dump).</summary>
    private static bool IsKnowledgeHubList(string? subdir)
    {
        if (string.IsNullOrWhiteSpace(subdir))
            return false;
        var p = subdir.Trim().Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal))
            p = p[2..];
        p = p.Trim('/');
        return p is ".";
    }

    /// <summary>
    /// MLP tag index over knowledge/**/*.md (<c>**Tags:**</c>): inventory / lookup / explain / resolve / aliases.
    /// </summary>
    /// <summary>CDP-ADR-0218 unified recall facade (corpus then hot).</summary>
    public string RecallKnowledge(
        string query,
        string? layer = null,
        int limit = 15,
        string? activeScope = null,
        string? primaryProjectId = null,
        bool scopeOnly = false,
        string? workspacePath = null) =>
        KnowledgeRecallFacade.Recall(
            this,
            query,
            layer,
            limit,
            activeScope,
            primaryProjectId,
            scopeOnly,
            workspacePath);

    public string QueryKnowledgeTags(
        string? knowledgePath,
        string? tag = null,
        string? subdir = null,
        string? knowledgeRootId = null,
        int limit = 50,
        string? mode = null,
        string? query = null,
        bool ssotOnly = false,
        bool includeRelated = true,
        bool refresh = false,
        string? activeScope = null,
        string? primaryProjectId = null,
        bool scopeOnly = false)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeRoot = ResolveBundleDir(root);
        var searchDir = string.IsNullOrWhiteSpace(subdir)
            ? knowledgeRoot
            : Path.Combine(knowledgeRoot, ValidateKnowledgeRelativePath(subdir.Trim().Replace('\\', '/')));
        var tagOrQuery = string.IsNullOrWhiteSpace(query) ? tag : query;
        return KnowledgeTagIndex.Query(
            knowledgeRoot,
            searchDir,
            mode,
            tagOrQuery,
            ssotOnly,
            includeRelated,
            limit,
            refresh,
            activeScope,
            primaryProjectId,
            scopeOnly);
    }

    private void InvalidateKnowledgeTagIndex(string repoRoot, params string[] changedRelativePaths)
    {
        var knowledgeDir = ResolveBundleDir(repoRoot);
        KnowledgeTagIndex.Invalidate(knowledgeDir);
        InvalidateKnowledgeGraphCache(knowledgeDir, changedRelativePaths);
    }

    private static readonly JsonSerializerOptions JsonOptions = AigJson.Indented;

    private static readonly JsonSerializerOptions JsonNoNullsOptions = new(AigJson.Indented)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public string WriteKnowledgeFile(string? knowledgePath, string filePath, string content, string? knowledgeRootId = null, bool allowShrink = false)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        EnsureGitCleanForWrite(root, fullPath, filePath);
        if (File.Exists(fullPath))
        {
            var current = File.ReadAllText(fullPath, Encoding.UTF8);
            // Same policy as cdp_buffer allow_shrink: shorter full rewrite needs explicit intent.
            if (!allowShrink && content.Length < current.Length)
            {
                throw new InvalidOperationException(
                    $"Refusing shrink write of '{filePath}' ({current.Length} → {content.Length} chars). " +
                    "Pass allow_shrink=true when the shorter body is intentional " +
                    "(or use append_knowledge_file / upsert_knowledge_section).");
            }
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, content, Utf8NoBom);
        InvalidateKnowledgeTagIndex(root, filePath);
        GitCommitKnowledge(root, fullPath, $"write");
        return "OK";
    }

    public string AppendKnowledgeFile(string? knowledgePath, string filePath, string content, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        EnsureGitCleanForWrite(root, fullPath, filePath);
        var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : "";
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        var separator = existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "";
        File.WriteAllText(fullPath, existing + separator + content, Utf8NoBom);
        InvalidateKnowledgeTagIndex(root, filePath);
        GitCommitKnowledge(root, fullPath, "append");
        return "OK";
    }

    public string UpsertKnowledgeSection(string? knowledgePath, string filePath, string sectionId, string content, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        EnsureGitCleanForWrite(root, fullPath, filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : "";
        var next = SectionMarkup.UpsertBlock(existing, sectionId, content);
        File.WriteAllText(fullPath, next, Utf8NoBom);
        InvalidateKnowledgeTagIndex(root, filePath);
        GitCommitKnowledge(root, fullPath, $"upsert section {sectionId}");
        return "OK";
    }

    public string DeleteKnowledgeFile(string? knowledgePath, string filePath, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        EnsureGitCleanForWrite(root, fullPath, filePath);
        if (!File.Exists(fullPath))
            return "NO_CHANGES";
        File.Delete(fullPath);
        InvalidateKnowledgeTagIndex(root, filePath);
        GitCommitKnowledge(root, fullPath, "delete file");
        return "OK";
    }

    public string DeleteKnowledgeSection(string? knowledgePath, string filePath, string sectionId, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        EnsureGitCleanForWrite(root, fullPath, filePath);
        if (!File.Exists(fullPath))
            return "NO_CHANGES";
        var existing = File.ReadAllText(fullPath, Encoding.UTF8);
        var startMarker = $"<!-- section:{sectionId} -->";
        var endMarker = $"<!-- /section:{sectionId} -->";
        var start = existing.IndexOf(startMarker, StringComparison.Ordinal);
        var end = start >= 0 ? existing.IndexOf(endMarker, start, StringComparison.Ordinal) : -1;
        if (start < 0 || end < 0)
            return "NO_CHANGES";
        var before = existing[..start].TrimEnd('\r', '\n');
        var after = existing[(end + endMarker.Length)..].TrimStart('\r', '\n');
        var next = JoinBlocks(before, after);
        File.WriteAllText(fullPath, next, Utf8NoBom);
        InvalidateKnowledgeTagIndex(root, filePath);
        GitCommitKnowledge(root, fullPath, $"delete section {sectionId}");
        return "OK";
    }

    public string Read(string workspacePath)
    {
        var filePath = GetNotesPath(workspacePath);
        return File.Exists(filePath) ? File.ReadAllText(filePath, Encoding.UTF8) : "";
    }

    public string Write(string workspacePath, string content) =>
        SaveVersioned(GetNotesPath(workspacePath), content, "write");

    public string Append(string workspacePath, string contentToAppend)
    {
        var notesPath = GetNotesPath(workspacePath);
        var existing = File.Exists(notesPath) ? File.ReadAllText(notesPath, Encoding.UTF8) : "";
        var separator = existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "";
        return SaveVersioned(notesPath, existing + separator + contentToAppend, "append");
    }

    public string UpsertSection(string workspacePath, string sectionId, string content)
    {
        var notesPath = GetNotesPath(workspacePath);
        var existing = File.Exists(notesPath) ? File.ReadAllText(notesPath, Encoding.UTF8) : "";
        var next = SectionMarkup.UpsertBlock(existing, sectionId, content);
        return SaveVersioned(notesPath, next, $"upsert-{sectionId}");
    }

    public string DeleteSection(string workspacePath, string sectionId)
    {
        var notesPath = GetNotesPath(workspacePath);
        if (!File.Exists(notesPath))
            return "NO_CHANGES";
        var existing = File.ReadAllText(notesPath, Encoding.UTF8);
        var startMarker = $"<!-- section:{sectionId} -->";
        var endMarker = $"<!-- /section:{sectionId} -->";
        var start = existing.IndexOf(startMarker, StringComparison.Ordinal);
        var end = start >= 0 ? existing.IndexOf(endMarker, start, StringComparison.Ordinal) : -1;
        if (start < 0 || end < 0)
            return "NO_CHANGES";
        var before = existing[..start].TrimEnd('\r', '\n');
        var after = existing[(end + endMarker.Length)..].TrimStart('\r', '\n');
        var next = JoinBlocks(before, after);
        return SaveVersioned(notesPath, next, $"delete-{sectionId}");
    }

    public string ValidateSections(string workspacePath)
    {
        var notesPath = GetNotesPath(workspacePath);
        var existing = File.Exists(notesPath) ? File.ReadAllText(notesPath, Encoding.UTF8) : "";
        return SectionMarkup.ToJson(SectionMarkup.Analyze(existing));
    }

    public string NormalizeSections(string workspacePath, bool apply)
    {
        var notesPath = GetNotesPath(workspacePath);
        var existing = File.Exists(notesPath) ? File.ReadAllText(notesPath, Encoding.UTF8) : "";
        var normalized = SectionMarkup.Normalize(existing);
        var changed = !string.Equals(existing, normalized, StringComparison.Ordinal);
        if (!apply)
        {
            return JsonSerializer.Serialize(new
            {
                changed,
                before = SectionMarkup.Analyze(existing),
                after = SectionMarkup.Analyze(normalized),
                content = normalized.TrimEnd('\n')
            }, AigJson.IndentedSnakeCase);
        }

        if (!changed)
            return "NO_CHANGES";
        return SaveVersioned(notesPath, normalized, "normalize-sections");
    }

    public string ValidateKnowledgeSections(string? knowledgePath, string filePath, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : "";
        return SectionMarkup.ToJson(SectionMarkup.Analyze(existing));
    }

    public string NormalizeKnowledgeSections(string? knowledgePath, string filePath, bool apply, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var fullPath = GetKnowledgeFilePathFromRoot(root, filePath);
        var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : "";
        var normalized = SectionMarkup.Normalize(existing);
        var changed = !string.Equals(existing, normalized, StringComparison.Ordinal);
        if (!apply)
        {
            return JsonSerializer.Serialize(new
            {
                changed,
                before = SectionMarkup.Analyze(existing),
                after = SectionMarkup.Analyze(normalized),
                content = normalized.TrimEnd('\n')
            }, AigJson.IndentedSnakeCase);
        }

        if (!changed)
            return "NO_CHANGES";
        EnsureGitCleanForWrite(root, fullPath, filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, normalized, Utf8NoBom);
        InvalidateKnowledgeTagIndex(root, filePath);
        GitCommitKnowledge(root, fullPath, "normalize sections");
        return "OK";
    }

    public string ListRevisions(string workspacePath, int limit)
    {
        var notesPath = GetNotesPath(workspacePath);
        var revisionsDir = GetRevisionsDir(notesPath);
        if (!Directory.Exists(revisionsDir))
            return "[]";

        var revisions = Directory.GetFiles(revisionsDir, "*.md")
            .OrderByDescending(Path.GetFileName)
            .Take(limit)
            .Select(path =>
            {
                var info = new FileInfo(path);
                return new
                {
                    file = Path.GetFileName(path),
                    size_bytes = info.Length,
                    modified_utc = info.LastWriteTimeUtc.ToString("O")
                };
            })
            .ToArray();

        return JsonSerializer.Serialize(revisions, AigJson.Indented);
    }

    public string Rollback(string workspacePath, string? revisionFile)
    {
        var notesPath = GetNotesPath(workspacePath);
        var revisionsDir = GetRevisionsDir(notesPath);
        if (!Directory.Exists(revisionsDir))
            throw new ArgumentException("No revisions found.");

        var resolvedRevisionFile = revisionFile
            ?? Directory.GetFiles(revisionsDir, "*.md")
                .Select(Path.GetFileName)
                .OrderByDescending(name => name)
                .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(resolvedRevisionFile))
            throw new ArgumentException("No revisions found.");

        var revisionPath = Path.Combine(revisionsDir, resolvedRevisionFile);
        if (!File.Exists(revisionPath))
            throw new ArgumentException("revision_file not found.");

        var target = File.ReadAllText(revisionPath, Encoding.UTF8);
        var result = SaveVersioned(notesPath, target, $"rollback-{Path.GetFileNameWithoutExtension(resolvedRevisionFile)}");
        return result == "NO_CHANGES" ? $"NO_CHANGES ({resolvedRevisionFile})" : $"OK ({resolvedRevisionFile})";
    }

    public string Search(string workspacePath, string query, int limit)
    {
        var notes = Read(workspacePath);
        var lines = notes.Replace("\r\n", "\n").Split('\n');
        var totalMatches = 0;
        var returned = new List<object>();

        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            totalMatches++;
            if (returned.Count >= limit)
                continue;

            returned.Add(new
            {
                line = i + 1,
                text = lines[i]
            });
        }

        object payload = totalMatches == 0
            ? new
            {
                query,
                layer = "hot",
                searched = "agent-notes.md",
                total_matches = totalMatches,
                returned_matches = returned.Count,
                matches = returned,
                hint = "Corpus topics are not in hot agent-notes.md — use memory_world_recall_knowledge for KB/playbook/incident search.",
                try_next = new { tool = "memory_world_recall_knowledge", query }
            }
            : new
            {
                query,
                total_matches = totalMatches,
                returned_matches = returned.Count,
                matches = returned
            };

        return JsonSerializer.Serialize(payload, AigJson.Indented);
    }

    /// <summary>
    /// Atomic write + inline git commit (ADR-027). Snapshots (.revisions) are no longer created;
    /// history lives in git. Legacy .revisions stay readable via ListRevisions/Rollback.
    /// </summary>
    private string SaveVersioned(string notesPath, string newContent, string reason)
    {
        lock (_sync)
        {
            var hasCurrent = File.Exists(notesPath);
            var currentContent = hasCurrent ? File.ReadAllText(notesPath, Encoding.UTF8) : "";

            if (currentContent == newContent)
                return "NO_CHANGES";

            AtomicWriteAllText(notesPath, newContent);
            CommitHotNotes(notesPath, reason);
            return "OK";
        }
    }

    private static string GetRevisionsDir(string notesPath)
    {
        var dir = Path.GetDirectoryName(notesPath);
        if (string.IsNullOrWhiteSpace(dir))
            throw new ArgumentException("Invalid notes path.");
        return Path.Combine(dir, RevisionsDirName);
    }

    private static void AtomicWriteAllText(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(dir))
            throw new ArgumentException("Invalid target path.");

        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tempPath, content, Utf8NoBom);
        File.Move(tempPath, path, true);
    }

    /// <summary>ADR-027: git repo root for a knowledge root (cached per root), null when unversioned.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> GitRootCache = new(StringComparer.OrdinalIgnoreCase);

    private static string? GitRepoRootFor(string rootDir) =>
        GitRootCache.GetOrAdd(rootDir, static dir => GitHelper.FindRepoRoot(dir));

    private static bool ShouldAutoCommitKnowledgeWrite(string root)
    {
        var bundleDir = ResolveBundleDir(root);
        if (OkfBundleLocator.TryGetExplicitGitCommitMode(bundleDir, out var explicitAuto))
            return explicitAuto;

        if (!AgentNotesRuntime.IsConfigured)
            return true;

        return KnowledgeRootResolution.PathsEqual(
            bundleDir,
            ResolveBundleDir(AgentNotesRuntime.Settings.PrimaryKnowledgeRoot));
    }

    /// <summary>ADR-027: refuse to overwrite a file that carries uncommitted external edits when inline git commits are active.</summary>
    private static void EnsureGitCleanForWrite(string root, string fullPath, string knowledgeFilePath)
    {
        if (!ShouldAutoCommitKnowledgeWrite(root))
            return;

        var repo = GitRepoRootFor(root);
        if (repo is null)
            return; // unversioned root — startup check reports this loudly; writes proceed unprotected

        var rel = Path.GetRelativePath(repo, fullPath).Replace('\\', '/');
        if (GitHelper.IsFileDirty(repo, rel))
            throw new InvalidOperationException(
                $"git: '{knowledgeFilePath}' has uncommitted external edits. Commit or stash them first: " +
                $"git -C \"{repo}\" add -- {rel} && git -C \"{repo}\" commit. " +
                "MCP не пишет поверх незакоммиченных правок (ADR-027).");
    }

    /// <summary>ADR-027: path-scoped git commit right after the write (no debounce, no add -A) when inline git commits are active.</summary>
    private static void GitCommitKnowledge(string root, string fullPath, string operation)
    {
        if (!ShouldAutoCommitKnowledgeWrite(root))
            return;

        var repo = GitRepoRootFor(root);
        if (repo is null)
            return;

        var rel = Path.GetRelativePath(repo, fullPath).Replace('\\', '/');
        if (!GitHelper.TryCommit(repo, rel, $"MCP {operation}: {rel}", out _, out var detail))
            throw new InvalidOperationException($"git commit failed after {operation} of '{rel}': {detail}");
    }

    /// <summary>
    /// Commit the hot notes file. Only when it belongs to the configured KB repo, or sits at the top
    /// level of its own repo — never auto-commit into a foreign code repo that just happens to contain
    /// a nested .cascade-ide/agent-notes.md.
    /// </summary>
    private static void CommitHotNotes(string notesPath, string reason)
    {
        var dir = Path.GetDirectoryName(notesPath);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        var repo = GitRepoRootFor(dir);
        if (repo is null)
            return;

        var inKbRepo = AgentNotesRuntime.TryGetPrimaryKnowledgeRoot(out var kbRoot)
            && string.Equals(Path.GetFullPath(repo), Path.GetFullPath(kbRoot), StringComparison.OrdinalIgnoreCase);
        var atRepoTopLevel = string.Equals(
            Path.GetFullPath(dir).TrimEnd('\\', '/'),
            Path.GetFullPath(repo).TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);
        if (!inKbRepo && !atRepoTopLevel)
            return;

        var rel = Path.GetRelativePath(repo, notesPath).Replace('\\', '/');
        if (!GitHelper.TryCommit(repo, rel, $"MCP notes {reason}: {rel}", out _, out var detail))
            throw new InvalidOperationException($"git commit failed for hot notes ({reason}): {detail}");
    }

    private static string JoinBlocks(params string[] blocks)
    {
        var nonEmpty = blocks
            .Select(block => block.Trim('\r', '\n'))
            .Where(block => block.Length > 0)
            .ToArray();

        if (nonEmpty.Length == 0)
            return "";

        return string.Join("\n\n", nonEmpty) + "\n";
    }

    private static Dictionary<string, string> ParseSections(string notes)
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in SectionRegex.Matches(notes))
        {
            var id = match.Groups["id"].Value;
            var content = match.Groups["content"].Value.Trim('\r', '\n');
            sections[id] = content;
        }

        return sections;
    }
}
