using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AIGuiders.Platform.Modeling.Graphs;
using AgentNotes.Modeling;
using Microsoft.FSharp.Core;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

public sealed record OkfSectionSliceRule(
    [property: JsonPropertyName("source_file")] string SourceFile,
    [property: JsonPropertyName("target_file")] string TargetFile,
    [property: JsonPropertyName("include_sections")] IReadOnlyList<string>? IncludeSections = null,
    [property: JsonPropertyName("include_sections_from")] string? IncludeSectionsFrom = null,
    [property: JsonPropertyName("required_sections_json_file")] string? RequiredSectionsJsonFile = null,
    [property: JsonPropertyName("required_sections_json_property")] string? RequiredSectionsJsonProperty = null);

public sealed record OkfOverlayRule(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("exclude_globs")] IReadOnlyList<string>? ExcludeGlobs = null);

public sealed record OkfForbiddenRegexRule(
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("patterns")] IReadOnlyList<string>? Patterns = null,
    [property: JsonPropertyName("patterns_from_file")] string? PatternsFromFile = null,
    [property: JsonPropertyName("case_sensitive")] bool CaseSensitive = false,
    [property: JsonPropertyName("exclude_globs")] IReadOnlyList<string>? ExcludeGlobs = null);

public sealed record OkfBundleSliceSpec
{
    [JsonPropertyName("source_bundle")]
    public required string SourceBundle { get; init; }

    [JsonPropertyName("output_dir")]
    public required string OutputDir { get; init; }

    [JsonPropertyName("bundle_subdir")]
    public string? BundleSubdir { get; init; }

    [JsonPropertyName("where")]
    public JsonElement? Where { get; init; }

    [JsonPropertyName("closure_seeds")]
    public IReadOnlyList<string>? ClosureSeeds { get; init; }

    [JsonPropertyName("concepts_only")]
    public bool ConceptsOnly { get; init; }

    [JsonPropertyName("include_globs")]
    public IReadOnlyList<string>? IncludeGlobs { get; init; }

    [JsonPropertyName("include_files_from")]
    public IReadOnlyList<string>? IncludeFilesFrom { get; init; }

    [JsonPropertyName("exclude_globs")]
    public IReadOnlyList<string>? ExcludeGlobs { get; init; }

    [JsonPropertyName("exclude_files_from")]
    public IReadOnlyList<string>? ExcludeFilesFrom { get; init; }

    [JsonPropertyName("forbid_first_line_markers")]
    public IReadOnlyList<string>? ForbidFirstLineMarkers { get; init; }

    [JsonPropertyName("path_prefix_map")]
    public IReadOnlyDictionary<string, string>? PathPrefixMap { get; init; }

    [JsonPropertyName("section_slices")]
    public IReadOnlyList<OkfSectionSliceRule>? SectionSlices { get; init; }

    [JsonPropertyName("overlays")]
    public IReadOnlyList<OkfOverlayRule>? Overlays { get; init; }

    [JsonPropertyName("prune_dangling_section_links_in")]
    public IReadOnlyList<string>? PruneDanglingSectionLinksIn { get; init; }

    [JsonPropertyName("forbid_frontmatter")]
    public JsonElement? ForbidFrontmatter { get; init; }

    [JsonPropertyName("forbid_regexes")]
    public IReadOnlyList<OkfForbiddenRegexRule>? ForbidRegexes { get; init; }

    [JsonPropertyName("validate_okf")]
    public bool ValidateOkf { get; init; } = true;

    [JsonPropertyName("fail_on_graph_issues")]
    public bool FailOnGraphIssues { get; init; } = true;

    [JsonPropertyName("managed_targets")]
    public IReadOnlyList<string>? ManagedTargets { get; init; }

    [JsonPropertyName("apply_to_dir")]
    public string? ApplyToDir { get; init; }
}

public sealed partial class NotesStorage
{
    private static readonly Regex OpenSectionTagRegex = new(
        @"<!--\s*section:[^\s>]+\s*-->",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CloseSectionTagRegex = new(
        @"<!--\s*/section:[^\s>]+\s*-->",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Materializes a filtered, path-mapped OKF v0.3 subset bundle from <see cref="OkfBundleSliceSpec"/>,
    /// evaluates frontmatter and regex leak gates, validates the resulting OKF graph, and optionally
    /// syncs managed roots into an existing target checkout directory.
    /// </summary>
    public string SliceBundle(OkfBundleSliceSpec spec, out bool ok, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(spec.SourceBundle))
            throw new ArgumentException("source_bundle is required.");
        if (string.IsNullOrWhiteSpace(spec.OutputDir))
            throw new ArgumentException("output_dir is required.");

        var anchorDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(baseDirectory);

        var resolvedSourceRoot = ResolveRelativeToAnchor(anchorDir, spec.SourceBundle);
        var sourceBundleDir = OkfBundleLocator.ResolveBundleDirectory(resolvedSourceRoot);
        if (!Directory.Exists(sourceBundleDir))
            throw new DirectoryNotFoundException($"Source OKF bundle directory not found: '{sourceBundleDir}'.");

        var outputDir = ResolveRelativeToAnchor(anchorDir, spec.OutputDir);
        var bundleSubdirNorm = NormalizeRel(spec.BundleSubdir);
        var outputBundleDir = string.IsNullOrEmpty(bundleSubdirNorm)
            ? outputDir
            : Path.GetFullPath(Path.Combine(outputDir, bundleSubdirNorm.Replace('/', Path.DirectorySeparatorChar)));

        EnsureDisjointOutput(sourceBundleDir, outputDir, outputBundleDir);
        CleanDirectoryPreservingGit(outputDir);
        Directory.CreateDirectory(outputBundleDir);

        var includePatterns = CollectPatterns(anchorDir, sourceBundleDir, spec.IncludeGlobs, spec.IncludeFilesFrom);
        var excludePatterns = CollectPatterns(anchorDir, sourceBundleDir, spec.ExcludeGlobs, spec.ExcludeFilesFrom);
        var includeMatchers = includePatterns.Select(CompileGlobRegex).ToArray();
        var excludeMatchers = excludePatterns.Select(CompileGlobRegex).ToArray();

        var (sourceEntry, _) = GetOrBuildKnowledgeGraph(sourceBundleDir, refresh: true);
        var sourceGraph = sourceEntry.Graph;

        // 1. Select eligible concepts from the OKF graph via `where` and optional `closure_seeds`
        var whereFilter = ConceptFilterParser.ParseOptional(spec.Where);
        IEnumerable<ConceptNodeData> matchedConcepts = whereFilter is not null
            ? OkfBundleGraph.filterConceptsWithIndex(sourceEntry.FileIndex, whereFilter, FSharpOption<string>.None, sourceGraph)
            : sourceGraph.Nodes.Values.OfType<BundleNode.Concept>().Select(n => n.Item);

        var selectedConceptPaths = new HashSet<string>(
            matchedConcepts.Select(c => NormalizeRel(c.Id.ToRelativeFilePath())),
            StringComparer.OrdinalIgnoreCase);

        if (spec.ClosureSeeds is { Count: > 0 })
        {
            var closurePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawSeed in spec.ClosureSeeds)
            {
                if (string.IsNullOrWhiteSpace(rawSeed))
                    continue;
                var seedRel = ResolveExistingConceptPath(sourceBundleDir, rawSeed.Trim(), where: null);
                var closureNodes = OkfBundleGraph.dependencyClosure(
                    reverse: false,
                    Array.Empty<BundleEdgeKind>(),
                    ConceptId.Parse(seedRel),
                    sourceGraph);
                foreach (var node in closureNodes)
                    closurePaths.Add(NormalizeRel(node.Id.ToRelativeFilePath()));
            }

            selectedConceptPaths.IntersectWith(closurePaths);
        }

        // 2. Materialize bundle files into outputBundleDir
        var (_, allSourceFiles, _, _) = ScanKnowledgeDirectory(sourceBundleDir);
        var conceptsExported = 0;
        var extraFilesCopied = 0;
        var skippedInvalidFrontmatter = new List<string>();
        var exportedBundlePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRel in allSourceFiles.OrderBy(x => x, StringComparer.Ordinal))
        {
            var rel = NormalizeRel(rawRel);
            if (string.IsNullOrEmpty(rel))
                continue;

            var isBundleManifest = rel.Equals("index.md", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("profile.json", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("profile.yaml", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("profile.yml", StringComparison.OrdinalIgnoreCase);

            if (MatchesAny(rel, excludeMatchers))
                continue;

            if (!isBundleManifest && includeMatchers.Length > 0 && !MatchesAny(rel, includeMatchers))
                continue;

            var srcFullPath = Path.Combine(sourceBundleDir, rel.Replace('/', Path.DirectorySeparatorChar));
            var isMarkdown = rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

            if (!isBundleManifest && isMarkdown)
            {
                if (HasForbiddenFirstLineMarker(srcFullPath, spec.ForbidFirstLineMarkers))
                    continue;

                var isGraphConcept = ConceptId.TryParse(rel, out var cid)
                    && Graph.tryFindNode(BundleNodeId.NewConcept(cid.Value), sourceGraph) is { Value: BundleNode.Concept };

                if (isGraphConcept)
                {
                    if (!selectedConceptPaths.Contains(rel))
                        continue;
                    conceptsExported++;
                }
                else
                {
                    if (spec.ConceptsOnly)
                        continue;

                    // Security invariant: a .md file that begins with a YAML frontmatter fence `---`
                    // MUST NOT bypass `where` filtering as an untyped file if its YAML failed parsing.
                    if (StartsWithFrontmatterFence(srcFullPath))
                    {
                        skippedInvalidFrontmatter.Add(rel);
                        continue;
                    }

                    extraFilesCopied++;
                }
            }
            else
            {
                if (!isBundleManifest && spec.ConceptsOnly)
                    continue;
                extraFilesCopied++;
            }

            var mappedRel = ApplyPathPrefixMap(rel, spec.PathPrefixMap);
            var dstFullPath = Path.Combine(outputBundleDir, mappedRel.Replace('/', Path.DirectorySeparatorChar));
            EnsureInsideRoot(outputBundleDir, dstFullPath);
            CopyUtf8CleanOrBinary(srcFullPath, dstFullPath, isText: isMarkdown || IsTextExtension(mappedRel));
            exportedBundlePaths.Add(mappedRel);
        }

        // 3. Materialize section-sliced files
        var sectionSlicesWritten = 0;
        if (spec.SectionSlices is { Count: > 0 })
        {
            foreach (var rule in spec.SectionSlices)
            {
                ApplySectionSliceRule(anchorDir, outputDir, rule);
                sectionSlicesWritten++;
            }
        }

        // 4. Copy static overlays
        var overlayFilesCopied = 0;
        if (spec.Overlays is { Count: > 0 })
        {
            foreach (var rule in spec.Overlays)
                overlayFilesCopied += ApplyOverlayRule(anchorDir, outputDir, rule);
        }

        // 5. Prune sections in router/index markdown files referencing excluded bundle concepts
        if (spec.PruneDanglingSectionLinksIn is { Count: > 0 })
        {
            foreach (var relRouter in spec.PruneDanglingSectionLinksIn)
            {
                var normRouter = NormalizeRel(relRouter);
                if (string.IsNullOrEmpty(normRouter))
                    continue;
                var routerFull = Path.Combine(outputBundleDir, normRouter.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(routerFull))
                    PruneMissingBundleRefsFromHeadingSections(routerFull, bundleSubdirNorm, exportedBundlePaths);
            }
        }

        // 6. Validate output OKF bundle & evaluate leak gates
        KnowledgeGraphCache.TryRemove(outputBundleDir, out _);
        var (outEntry, _) = GetOrBuildKnowledgeGraph(outputBundleDir, refresh: true);

        var frontmatterLeaks = new List<string>();
        var forbidFilter = ConceptFilterParser.ParseOptional(spec.ForbidFrontmatter);
        if (forbidFilter is not null)
        {
            var leakedNodes = OkfBundleGraph.filterConceptsWithIndex(
                outEntry.FileIndex,
                forbidFilter,
                FSharpOption<string>.None,
                outEntry.Graph);
            foreach (var leaked in leakedNodes)
                frontmatterLeaks.Add(leaked.Id.ToRelativeFilePath());
        }

        var regexLeaks = new List<string>();
        if (spec.ForbidRegexes is { Count: > 0 })
        {
            foreach (var rule in spec.ForbidRegexes)
                EvaluateForbiddenRegexRule(anchorDir, outputDir, rule, regexLeaks);
        }

        var snapshot = GetOrComputeValidation(outEntry);
        var validationPayload = BuildValidationPayload(outEntry, limit: 50, includeWarnings: false);
        var validationPassed = !spec.ValidateOkf
            || (snapshot.OkfResult.ErrorCount == 0
                && (!spec.FailOnGraphIssues || snapshot.GraphValidation.Issues.Length == 0)
                && snapshot.AtlasFindings.Length == 0);

        ok = frontmatterLeaks.Count == 0 && regexLeaks.Count == 0 && validationPassed;

        // 7. Optional sync to target checkout directory (only when all gates & validation pass!)
        string? appliedTo = null;
        string[]? syncedTargets = null;
        if (ok && !string.IsNullOrWhiteSpace(spec.ApplyToDir))
        {
            var targetCheckout = ResolveRelativeToAnchor(anchorDir, spec.ApplyToDir);
            EnsureDisjointOutput(sourceBundleDir, targetCheckout, targetCheckout);
            syncedTargets = SyncManagedTargets(outputDir, targetCheckout, spec.ManagedTargets);
            appliedTo = targetCheckout;
            var targetBundle = OkfBundleLocator.ResolveBundleDirectory(targetCheckout);
            KnowledgeGraphCache.TryRemove(targetBundle, out _);
        }

        return JsonSerializer.Serialize(new
        {
            ok,
            source_bundle = sourceBundleDir,
            output_dir = outputDir,
            output_bundle = outputBundleDir,
            concepts_exported = conceptsExported,
            extra_files_copied = extraFilesCopied,
            section_slices_written = sectionSlicesWritten,
            overlay_files_copied = overlayFilesCopied,
            skipped_invalid_frontmatter = skippedInvalidFrontmatter.Count > 0 ? skippedInvalidFrontmatter : null,
            gates = new
            {
                ok = frontmatterLeaks.Count == 0 && regexLeaks.Count == 0,
                frontmatter_leak_count = frontmatterLeaks.Count,
                frontmatter_leaks = frontmatterLeaks.Count > 0 ? frontmatterLeaks : null,
                regex_leak_count = regexLeaks.Count,
                regex_leaks = regexLeaks.Count > 0 ? regexLeaks.Take(50).ToArray() : null
            },
            validation = validationPayload,
            applied_to = appliedTo,
            synced_targets = syncedTargets
        }, JsonNoNullsOptions);
    }

    private static string ResolveRelativeToAnchor(string anchorDir, string rawPath)
    {
        var trimmed = rawPath.Trim();
        return Path.IsPathRooted(trimmed)
            ? Path.GetFullPath(trimmed)
            : Path.GetFullPath(Path.Combine(anchorDir, trimmed));
    }

    private static string NormalizeRel(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        var p = path.Trim().Replace('\\', '/').TrimStart('/');
        while (p.StartsWith("./", StringComparison.Ordinal))
            p = p[2..];
        return p.Trim('/');
    }

    private static void EnsureDisjointOutput(string sourceBundleDir, string outputDir, string outputBundleDir)
    {
        var src = Path.GetFullPath(sourceBundleDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var outRoot = Path.GetFullPath(outputDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var outBundle = Path.GetFullPath(outputBundleDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (string.Equals(src, outRoot, cmp)
            || string.Equals(src, outBundle, cmp)
            || src.StartsWith(outRoot + Path.DirectorySeparatorChar, cmp))
        {
            throw new InvalidOperationException(
                $"Refusing to slice into '{outputDir}' because it overlaps source bundle '{sourceBundleDir}'.");
        }
    }

    private static void EnsureInsideRoot(string rootDir, string candidatePath)
    {
        if (!BundlePathResolver.IsInsideBundle(rootDir, candidatePath))
            throw new InvalidOperationException($"Target path '{candidatePath}' escapes output root '{rootDir}'.");
    }

    private static void CleanDirectoryPreservingGit(string dirPath)
    {
        if (!Directory.Exists(dirPath))
        {
            Directory.CreateDirectory(dirPath);
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(dirPath))
        {
            var name = Path.GetFileName(entry);
            if (string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase))
                continue;

            if (Directory.Exists(entry))
                Directory.Delete(entry, recursive: true);
            else
                File.Delete(entry);
        }
    }

    private static List<string> CollectPatterns(
        string anchorDir,
        string sourceBundleDir,
        IReadOnlyList<string>? inlinePatterns,
        IReadOnlyList<string>? patternFiles)
    {
        var list = new List<string>();
        if (inlinePatterns is not null)
        {
            foreach (var p in inlinePatterns)
            {
                if (!string.IsNullOrWhiteSpace(p))
                    list.Add(p.Trim().Replace('\\', '/'));
            }
        }

        if (patternFiles is not null)
        {
            foreach (var rawFile in patternFiles)
            {
                if (string.IsNullOrWhiteSpace(rawFile))
                    continue;
                var filePath = ResolvePatternFile(anchorDir, sourceBundleDir, rawFile);
                foreach (var line in File.ReadAllLines(filePath, Encoding.UTF8))
                {
                    var t = line.Trim();
                    if (t.Length == 0 || t.StartsWith('#'))
                        continue;
                    list.Add(t.Replace('\\', '/'));
                }
            }
        }

        return list;
    }

    private static string ResolvePatternFile(string anchorDir, string sourceBundleDir, string rawFile)
    {
        var candidateAnchor = ResolveRelativeToAnchor(anchorDir, rawFile);
        if (File.Exists(candidateAnchor))
            return candidateAnchor;

        var candidateBundle = Path.GetFullPath(Path.Combine(sourceBundleDir, rawFile.Trim()));
        if (File.Exists(candidateBundle))
            return candidateBundle;

        throw new FileNotFoundException($"Pattern list file not found: '{rawFile}'.", candidateAnchor);
    }

    internal static Regex CompileGlobRegex(string rawPattern)
    {
        var p = rawPattern.Trim().Replace('\\', '/').TrimStart('/');
        if (p.EndsWith('/'))
        {
            var dirCore = p.TrimEnd('/');
            if (dirCore.StartsWith("**/"))
            {
                var seg = Regex.Escape(dirCore[3..]);
                return new Regex($"^(?:.+/)?{seg}(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
            }
            if (dirCore.StartsWith('.'))
            {
                var seg = Regex.Escape(dirCore);
                return new Regex($"^(?:.+/)?{seg}(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
            }

            var escapedPrefix = Regex.Escape(dirCore);
            return new Regex($"^{escapedPrefix}(?:/.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
        }

        if (p.Contains("**", StringComparison.Ordinal))
        {
            var sb = new StringBuilder("^");
            for (var i = 0; i < p.Length; i++)
            {
                if (i + 2 < p.Length && p[i] == '*' && p[i + 1] == '*' && p[i + 2] == '/')
                {
                    sb.Append("(?:.+/)?");
                    i += 2;
                }
                else if (i + 2 < p.Length && p[i] == '/' && p[i + 1] == '*' && p[i + 2] == '*')
                {
                    sb.Append("(?:/.*)?");
                    i += 2;
                }
                else if (i + 1 < p.Length && p[i] == '*' && p[i + 1] == '*')
                {
                    sb.Append(".*");
                    i += 1;
                }
                else if (p[i] == '*')
                {
                    sb.Append("[^/]*");
                }
                else if (p[i] == '?')
                {
                    sb.Append("[^/]");
                }
                else
                {
                    sb.Append(Regex.Escape(p[i].ToString()));
                }
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
        }

        if (p.Contains('*') || p.Contains('?'))
        {
            var likeRegex = "^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return new Regex(likeRegex, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
        }

        return new Regex("^" + Regex.Escape(p) + "$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }

    private static bool MatchesAny(string rel, Regex[] matchers)
    {
        foreach (var rx in matchers)
        {
            if (rx.IsMatch(rel))
                return true;
        }
        return false;
    }

    private static bool StartsWithFrontmatterFence(string filePath)
    {
        using var reader = new StreamReader(filePath, Encoding.UTF8);
        var first = reader.ReadLine();
        return first is not null && string.Equals(first.Trim(), "---", StringComparison.Ordinal);
    }

    private static bool HasForbiddenFirstLineMarker(string filePath, IReadOnlyList<string>? markers)
    {
        if (markers is not { Count: > 0 })
            return false;
        using var reader = new StreamReader(filePath, Encoding.UTF8);
        var first = reader.ReadLine();
        if (string.IsNullOrEmpty(first))
            return false;
        foreach (var m in markers)
        {
            if (!string.IsNullOrWhiteSpace(m) && first.Contains(m, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string ApplyPathPrefixMap(string rel, IReadOnlyDictionary<string, string>? prefixMap)
    {
        if (prefixMap is null || prefixMap.Count == 0)
            return rel;

        foreach (var kv in prefixMap)
        {
            var from = NormalizeRel(kv.Key);
            var to = NormalizeRel(kv.Value);
            if (string.IsNullOrEmpty(from))
                continue;
            if (rel.Equals(from, StringComparison.OrdinalIgnoreCase))
                return to;
            if (rel.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrEmpty(to) ? rel[(from.Length + 1)..] : to + rel[from.Length..];
        }

        return rel;
    }

    private static bool IsTextExtension(string rel) =>
        Path.GetExtension(rel).ToLowerInvariant() is
            ".md" or ".json" or ".yaml" or ".yml" or ".toml" or ".txt" or ".ps1" or ".gitignore" or ".gitattributes" or ".editorconfig" or "";

    private static void CopyUtf8CleanOrBinary(string srcFullPath, string dstFullPath, bool isText)
    {
        var dir = Path.GetDirectoryName(dstFullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        if (isText)
        {
            var text = File.ReadAllText(srcFullPath, Encoding.UTF8);
            if (text.StartsWith('\uFEFF'))
                text = text[1..];
            File.WriteAllText(dstFullPath, text, Utf8NoBom);
        }
        else
        {
            File.Copy(srcFullPath, dstFullPath, overwrite: true);
        }
    }

    private static void ApplySectionSliceRule(string anchorDir, string outputDir, OkfSectionSliceRule rule)
    {
        var srcPath = ResolveRelativeToAnchor(anchorDir, rule.SourceFile);
        if (!File.Exists(srcPath))
            throw new FileNotFoundException($"Section slice source file not found: '{srcPath}'.", srcPath);

        var includeIds = new List<string>();
        if (rule.IncludeSections is { Count: > 0 })
            includeIds.AddRange(rule.IncludeSections.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));

        if (!string.IsNullOrWhiteSpace(rule.IncludeSectionsFrom))
        {
            var incPath = ResolveRelativeToAnchor(anchorDir, rule.IncludeSectionsFrom);
            foreach (var line in File.ReadAllLines(incPath, Encoding.UTF8))
            {
                var t = line.Trim();
                if (t.Length > 0 && !t.StartsWith('#'))
                    includeIds.Add(t);
            }
        }

        if (includeIds.Count == 0)
            throw new InvalidOperationException($"Section slice for '{rule.TargetFile}' has an empty include_sections list.");

        if (!string.IsNullOrWhiteSpace(rule.RequiredSectionsJsonFile)
            && !string.IsNullOrWhiteSpace(rule.RequiredSectionsJsonProperty))
        {
            var reqFile = ResolveRelativeToAnchor(anchorDir, rule.RequiredSectionsJsonFile);
            using var reqDoc = JsonDocument.Parse(File.ReadAllText(reqFile, Encoding.UTF8));
            if (!reqDoc.RootElement.TryGetProperty(rule.RequiredSectionsJsonProperty, out var arrEl)
                || arrEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(
                    $"Required sections property '{rule.RequiredSectionsJsonProperty}' not found as array in '{reqFile}'.");
            }

            var includeSet = new HashSet<string>(includeIds, StringComparer.Ordinal);
            var missingRequired = arrEl.EnumerateArray()
                .Select(e => e.GetString()?.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s) && !includeSet.Contains(s!))
                .ToArray();
            if (missingRequired.Length > 0)
            {
                throw new InvalidOperationException(
                    $"Required sections missing from section slice '{rule.TargetFile}': {string.Join(", ", missingRequired)}.");
            }
        }

        var raw = File.ReadAllText(srcPath, Encoding.UTF8);
        var openCount = OpenSectionTagRegex.Matches(raw).Count;
        var closeCount = CloseSectionTagRegex.Matches(raw).Count;
        var blocks = SectionMarkup.EnumerateCompleteBlocks(raw);
        if (openCount != closeCount || openCount != blocks.Count)
        {
            throw new InvalidOperationException(
                $"Unpaired section markers in '{srcPath}' (open={openCount}, close={closeCount}, complete={blocks.Count}).");
        }

        var includeLookup = new HashSet<string>(includeIds, StringComparer.Ordinal);
        var seenIncluded = new HashSet<string>(StringComparer.Ordinal);
        var chunks = new List<string>();

        foreach (var block in blocks)
        {
            if (!includeLookup.Contains(block.Id))
                continue;
            if (!seenIncluded.Add(block.Id))
                throw new InvalidOperationException($"Duplicate published section '{block.Id}' in '{srcPath}'.");
            chunks.Add($"<!-- section:{block.Id} -->\n{block.Content.Trim()}\n<!-- /section:{block.Id} -->");
        }

        var missingInDoc = includeIds.Where(id => !seenIncluded.Contains(id)).ToArray();
        if (missingInDoc.Length > 0)
        {
            throw new InvalidOperationException(
                $"Declared section(s) not found in '{srcPath}': {string.Join(", ", missingInDoc)}.");
        }

        var dstPath = Path.Combine(outputDir, NormalizeRel(rule.TargetFile).Replace('/', Path.DirectorySeparatorChar));
        EnsureInsideRoot(outputDir, dstPath);
        var dstDir = Path.GetDirectoryName(dstPath);
        if (!string.IsNullOrWhiteSpace(dstDir))
            Directory.CreateDirectory(dstDir);
        File.WriteAllText(dstPath, string.Join("\n\n", chunks) + "\n", Utf8NoBom);
    }

    private static int ApplyOverlayRule(string anchorDir, string outputDir, OkfOverlayRule rule)
    {
        var src = ResolveRelativeToAnchor(anchorDir, rule.Source);
        var targetRel = NormalizeRel(rule.Target);
        var dst = string.IsNullOrEmpty(targetRel)
            ? outputDir
            : Path.Combine(outputDir, targetRel.Replace('/', Path.DirectorySeparatorChar));
        EnsureInsideRoot(outputDir, dst);

        if (File.Exists(src))
        {
            CopyUtf8CleanOrBinary(src, dst, isText: IsTextExtension(src));
            return 1;
        }

        if (!Directory.Exists(src))
            throw new FileNotFoundException($"Overlay source not found: '{src}'.", src);

        var excludeMatchers = (rule.ExcludeGlobs ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(CompileGlobRegex)
            .ToArray();

        var count = 0;
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = NormalizeRel(Path.GetRelativePath(src, file));
            if (rel.StartsWith('.'))
                continue;
            if (MatchesAny(rel, excludeMatchers))
                continue;

            var dstFile = Path.Combine(dst, rel.Replace('/', Path.DirectorySeparatorChar));
            EnsureInsideRoot(outputDir, dstFile);
            CopyUtf8CleanOrBinary(file, dstFile, isText: IsTextExtension(rel));
            count++;
        }

        return count;
    }

    private static void PruneMissingBundleRefsFromHeadingSections(
        string routerFullPath,
        string bundleSubdirNorm,
        HashSet<string> exportedBundlePaths)
    {
        var content = File.ReadAllText(routerFullPath, Encoding.UTF8).Replace("\r\n", "\n");
        var prefix = string.IsNullOrEmpty(bundleSubdirNorm) ? "knowledge/" : bundleSubdirNorm + "/";
        var refRegex = new Regex(Regex.Escape(prefix) + @"([^\s\)`\""\]]+\.md)", RegexOptions.CultureInvariant);

        var parts = Regex.Split(content, @"(?m)^## ");
        if (parts.Length <= 1)
            return;

        var kept = new List<string>(parts.Length - 1);
        for (var i = 1; i < parts.Length; i++)
        {
            var section = parts[i];
            var hasMissing = false;
            foreach (Match m in refRegex.Matches(section))
            {
                var relRef = NormalizeRel(m.Groups[1].Value);
                if (!string.IsNullOrEmpty(relRef) && !exportedBundlePaths.Contains(relRef))
                {
                    hasMissing = true;
                    break;
                }
            }

            if (!hasMissing)
                kept.Add("## " + section.TrimEnd());
        }

        var updated = parts[0].TrimEnd() + "\n\n" + string.Join("\n\n", kept) + "\n";
        File.WriteAllText(routerFullPath, updated, Utf8NoBom);
    }

    private static void EvaluateForbiddenRegexRule(
        string anchorDir,
        string outputDir,
        OkfForbiddenRegexRule rule,
        List<string> leaks)
    {
        var rawPatterns = new List<string>();
        if (rule.Patterns is not null)
            rawPatterns.AddRange(rule.Patterns.Where(p => !string.IsNullOrWhiteSpace(p)));

        if (!string.IsNullOrWhiteSpace(rule.PatternsFromFile))
        {
            var file = ResolveRelativeToAnchor(anchorDir, rule.PatternsFromFile);
            foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
            {
                var t = line.Trim();
                if (t.Length > 0 && !t.StartsWith('#'))
                    rawPatterns.Add(t);
            }
        }

        if (rawPatterns.Count == 0)
            return;

        var options = RegexOptions.Compiled | RegexOptions.CultureInvariant
            | (rule.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        var regexes = rawPatterns.Select(p => (Pattern: p, Rx: new Regex(p, options))).ToArray();
        var excludeMatchers = (rule.ExcludeGlobs ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(CompileGlobRegex)
            .ToArray();

        var label = string.IsNullOrWhiteSpace(rule.Name) ? "forbid_regex" : rule.Name;
        foreach (var mdFile in Directory.EnumerateFiles(outputDir, "*.md", SearchOption.AllDirectories))
        {
            var rel = NormalizeRel(Path.GetRelativePath(outputDir, mdFile));
            if (MatchesAny(rel, excludeMatchers))
                continue;

            var text = File.ReadAllText(mdFile, Encoding.UTF8);
            foreach (var (pat, rx) in regexes)
            {
                var m = rx.Match(text);
                if (m.Success)
                    leaks.Add($"{rel} [{label}]: matched '{pat}'");
            }
        }
    }

    private static string[] SyncManagedTargets(
        string outputDir,
        string targetCheckoutDir,
        IReadOnlyList<string>? explicitTargets)
    {
        Directory.CreateDirectory(targetCheckoutDir);
        var names = explicitTargets is { Count: > 0 }
            ? explicitTargets.Where(t => !string.IsNullOrWhiteSpace(t)).Select(NormalizeRel).ToArray()
            : Directory.EnumerateFileSystemEntries(outputDir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n) && !string.Equals(n, ".git", StringComparison.OrdinalIgnoreCase))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

        var synced = new List<string>();
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name) || string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase))
                continue;

            var src = Path.Combine(outputDir, name.Replace('/', Path.DirectorySeparatorChar));
            var dst = Path.Combine(targetCheckoutDir, name.Replace('/', Path.DirectorySeparatorChar));
            EnsureInsideRoot(targetCheckoutDir, dst);

            if (Directory.Exists(dst))
                Directory.Delete(dst, recursive: true);
            else if (File.Exists(dst))
                File.Delete(dst);

            if (File.Exists(src))
            {
                CopyUtf8CleanOrBinary(src, dst, isText: IsTextExtension(src));
                synced.Add(name);
            }
            else if (Directory.Exists(src))
            {
                foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(src, file);
                    var dstFile = Path.Combine(dst, rel);
                    CopyUtf8CleanOrBinary(file, dstFile, isText: IsTextExtension(file));
                }
                synced.Add(name);
            }
        }

        return synced.ToArray();
    }
}
