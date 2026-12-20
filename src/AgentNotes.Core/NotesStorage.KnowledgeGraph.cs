using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using AIGuiders.Platform.Modeling.Graphs;
using AgentNotes.Modeling;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

public sealed partial class NotesStorage
{
    private sealed record CachedKnowledgeFileState(
        string RelativePath,
        long LastWriteTimeUtcTicks,
        long Length,
        BundleFile File,
        PreparedConcept? Prepared);

    private sealed class CachedValidationSnapshot
    {
        public required IBundleValidator Validator { get; init; }
        public required DateTimeOffset CachedAtUtc { get; init; }
        public required BundleValidationResult OkfResult { get; init; }
        public required GraphValidationResult<BundleNodeId, BundleEdge> GraphValidation { get; init; }
        public required AtlasFinding[] AtlasFindings { get; init; }
    }

    private sealed class KnowledgeGraphCacheEntry
    {
        public required string Stamp { get; init; }
        public required BundleContent Bundle { get; init; }
        public required Graph<BundleNodeId, BundleNode, BundleEdge> Graph { get; init; }
        public required Graph<FileIndexNodeId, FileIndexNode, FileIndexEdge> FileIndex { get; init; }
        public required IReadOnlyDictionary<string, CachedKnowledgeFileState> FileStates { get; init; }
        public required LoadedBundleProfile Profile { get; init; }
        public readonly ConcurrentDictionary<string, byte> DirtyPaths = new(StringComparer.OrdinalIgnoreCase);
        public volatile bool Invalidated;
        public volatile bool ForceReparseAll;
        public CachedValidationSnapshot? Validation;
        public readonly object ValidationLock = new();
    }

    private static readonly ConcurrentDictionary<string, KnowledgeGraphCacheEntry> KnowledgeGraphCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static void InvalidateKnowledgeGraphCache(string knowledgeDirAbsolute, params string[] changedRelativePaths)
    {
        if (string.IsNullOrWhiteSpace(knowledgeDirAbsolute))
            return;

        var root = Path.GetFullPath(knowledgeDirAbsolute);
        if (!KnowledgeGraphCache.TryGetValue(root, out var existing))
            return;

        existing.Invalidated = true;
        if (changedRelativePaths.Length == 0)
        {
            existing.ForceReparseAll = true;
            return;
        }

        foreach (var path in changedRelativePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            var norm = path.Replace('\\', '/').TrimStart('/');
            existing.DirtyPaths[norm] = 1;
        }
    }

    /// <summary>
    /// Queries and validates the OKF + Atlas knowledge graph over <c>knowledge/</c>
    /// (<c>mode = validate | slice | path | mermaid</c>).
    /// </summary>
    public string QueryKnowledgeGraph(
        string? knowledgePath,
        string mode = "validate",
        string? conceptId = null,
        string? targetId = null,
        int hops = 1,
        int limit = 100,
        bool refresh = false,
        string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);
        if (!Directory.Exists(knowledgeDir))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                mode = (mode ?? "validate").Trim().ToLowerInvariant(),
                knowledge_root = knowledgeDir,
                error = "knowledge_dir_not_found"
            }, JsonOptions);
        }

        var normalizedMode = string.IsNullOrWhiteSpace(mode) ? "validate" : mode.Trim().ToLowerInvariant();
        var clampedHops = Math.Clamp(hops, 1, 4);
        var clampedLimit = Math.Clamp(limit, 1, 500);

        var (entry, cacheState) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh);
        var graph = entry.Graph;

        return normalizedMode switch
        {
            "validate" => BuildGraphValidateJson(knowledgeDir, cacheState, entry, clampedLimit),
            "slice" => BuildGraphSliceJson(knowledgeDir, cacheState, graph, conceptId, clampedHops, clampedLimit),
            "path" => BuildGraphPathJson(knowledgeDir, cacheState, graph, conceptId, targetId),
            "mermaid" => BuildGraphMermaidJson(knowledgeDir, cacheState, graph, conceptId, clampedHops),
            "closure" => BuildGraphClosureJson(knowledgeDir, cacheState, graph, conceptId, reverse: false, clampedLimit),
            "dependents" => BuildGraphClosureJson(knowledgeDir, cacheState, graph, conceptId, reverse: true, clampedLimit),
            _ => throw new ArgumentException($"Unsupported knowledge_graph mode '{mode}'. Expected validate | slice | path | mermaid | closure | dependents.")
        };
    }

    private sealed record ScannedMarkdownFile(
        string RelativePath,
        string FullPath,
        long LastWriteTimeUtcTicks,
        long Length);

    private (KnowledgeGraphCacheEntry Entry, string CacheState) GetOrBuildKnowledgeGraph(string knowledgeDir, bool refresh)
    {
        var (stamp, allFiles, allDirs, mdFiles) = ScanKnowledgeDirectory(knowledgeDir);
        KnowledgeGraphCache.TryGetValue(knowledgeDir, out var cached);

        if (!refresh
            && cached is not null
            && !cached.Invalidated
            && !cached.ForceReparseAll
            && cached.DirtyPaths.IsEmpty
            && string.Equals(cached.Stamp, stamp, StringComparison.Ordinal)
            && cached.FileStates.Count == mdFiles.Count)
        {
            return (cached, "hit");
        }

        var cacheState = refresh ? "refresh" : "miss";
        var canReuse = !refresh && cached is not null && !cached.ForceReparseAll;
        var nextStates = new CachedKnowledgeFileState[mdFiles.Count];
        var toParseIndices = new List<int>();

        for (var i = 0; i < mdFiles.Count; i++)
        {
            var item = mdFiles[i];
            if (canReuse
                && cached!.FileStates.TryGetValue(item.RelativePath, out var prev)
                && !cached.DirtyPaths.ContainsKey(item.RelativePath)
                && prev.LastWriteTimeUtcTicks == item.LastWriteTimeUtcTicks
                && prev.Length == item.Length)
            {
                nextStates[i] = prev;
            }
            else
            {
                toParseIndices.Add(i);
            }
        }

        if (toParseIndices.Count > 16)
        {
            Parallel.For(0, toParseIndices.Count, k =>
            {
                var idx = toParseIndices[k];
                nextStates[idx] = ReadAndPrepareKnowledgeFile(mdFiles[idx]);
            });
        }
        else
        {
            foreach (var idx in toParseIndices)
            {
                nextStates[idx] = ReadAndPrepareKnowledgeFile(mdFiles[idx]);
            }
        }

        var bundleFiles = new BundleFile[nextStates.Length];
        var stateMap = new Dictionary<string, CachedKnowledgeFileState>(nextStates.Length, StringComparer.OrdinalIgnoreCase);
        var prepared = new List<PreparedConcept>(nextStates.Length);

        for (var i = 0; i < nextStates.Length; i++)
        {
            var st = nextStates[i];
            bundleFiles[i] = st.File;
            stateMap[st.RelativePath] = st;
            if (st.Prepared is not null)
                prepared.Add(st.Prepared);
        }

        var bundle = new BundleContent(knowledgeDir, bundleFiles, allFiles, allDirs);
        var built = OkfBundleGraph.buildFromPreparedWithIndex(bundle, prepared);
        var loadedProfile = OkfBundleLocator.LoadProfileForBundle(knowledgeDir, prepared, _bundleValidator);
        var fresh = new KnowledgeGraphCacheEntry
        {
            Stamp = stamp,
            Bundle = bundle,
            Graph = built.Graph,
            FileIndex = built.FileIndex,
            FileStates = stateMap,
            Profile = loadedProfile
        };
        KnowledgeGraphCache[knowledgeDir] = fresh;
        return (fresh, cacheState);
    }

    private CachedKnowledgeFileState ReadAndPrepareKnowledgeFile(ScannedMarkdownFile item)
    {
        var raw = File.ReadAllText(item.FullPath, Encoding.UTF8);
        var content = raw.StartsWith('\uFEFF') ? raw[1..] : raw;
        var file = new BundleFile(item.RelativePath, content);
        var preparedOpt = OkfBundleGraph.tryPrepareConcept(_conceptReader, file);
        return new CachedKnowledgeFileState(
            item.RelativePath,
            item.LastWriteTimeUtcTicks,
            item.Length,
            file,
            preparedOpt is not null ? preparedOpt.Value : null);
    }

    private static (string Stamp, HashSet<string> AllFiles, HashSet<string> AllDirs, List<ScannedMarkdownFile> MdFiles)
        ScanKnowledgeDirectory(string knowledgeDir)
    {
        var fullRoot = Path.GetFullPath(knowledgeDir);
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var allFiles = new HashSet<string>(comparison);
        var allDirs = new HashSet<string>(comparison);
        var mdFiles = new List<ScannedMarkdownFile>();
        var visitedDirs = new HashSet<string>(comparison);

        var rootDir = new DirectoryInfo(fullRoot);
        if (IsReparsePointEscapingBundle(fullRoot, rootDir, out var resolvedRoot))
            return ("0:0:0", allFiles, allDirs, mdFiles);

        visitedDirs.Add(resolvedRoot ?? rootDir.FullName);

        var maxTicks = 0L;
        var totalBytes = 0L;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = current.EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry.Name.StartsWith('.'))
                    continue;

                if (entry is DirectoryInfo subDir)
                {
                    if (IsReparsePointEscapingBundle(fullRoot, subDir, out var resolvedSub))
                        continue;

                    if (!visitedDirs.Add(resolvedSub ?? subDir.FullName))
                        continue;

                    var relDir = Path.GetRelativePath(fullRoot, subDir.FullName).Replace('\\', '/').TrimStart('/');
                    allDirs.Add(relDir);
                    stack.Push(subDir);
                }
                else if (entry is FileInfo file)
                {
                    if (IsReparsePointEscapingBundle(fullRoot, file, out _))
                        continue;

                    var rel = Path.GetRelativePath(fullRoot, file.FullName).Replace('\\', '/').TrimStart('/');
                    allFiles.Add(rel);

                    if (file.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    {
                        var ticks = file.LastWriteTimeUtc.Ticks;
                        var len = file.Length;
                        if (ticks > maxTicks)
                            maxTicks = ticks;
                        totalBytes += len;
                        mdFiles.Add(new ScannedMarkdownFile(rel, file.FullName, ticks, len));
                    }
                }
            }
        }

        mdFiles.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.Ordinal));
        var stamp = $"{mdFiles.Count}:{maxTicks}:{totalBytes}";
        return (stamp, allFiles, allDirs, mdFiles);
    }

    private static bool IsReparsePointEscapingBundle(string fullRoot, FileSystemInfo info, out string? resolvedFullPath)
    {
        resolvedFullPath = null;
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
            return false;

        try
        {
            if (info.LinkTarget is not null)
            {
                var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                if (resolved is not null)
                {
                    resolvedFullPath = resolved.FullName;
                    if (!BundlePathResolver.IsInsideBundle(fullRoot, resolved.FullName))
                        return true;
                }
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    private CachedValidationSnapshot GetOrComputeValidation(KnowledgeGraphCacheEntry entry)
    {
        var now = DateTimeOffset.UtcNow;
        var activeValidator = entry.Profile.Validator;
        var existing = entry.Validation;
        if (existing is not null
            && ReferenceEquals(existing.Validator, activeValidator)
            && (now - existing.CachedAtUtc) < TimeSpan.FromMinutes(5))
        {
            return existing;
        }

        lock (entry.ValidationLock)
        {
            existing = entry.Validation;
            if (existing is not null
                && ReferenceEquals(existing.Validator, activeValidator)
                && (now - existing.CachedAtUtc) < TimeSpan.FromMinutes(5))
            {
                return existing;
            }

            var okfResult = activeValidator.Validate(entry.Bundle);
            var graphValidation = OkfBundleGraph.validateWithRules(entry.Profile.GraphRules, entry.Graph);
            var atlasFindings = entry.Profile.GraphRules.EnableAtlasContourCheck
                ? entry.Graph.Nodes.Values
                    .OfType<BundleNode.Concept>()
                    .SelectMany(c => AtlasValidation.validateContourLocation(c.Item.Id.ToRelativeFilePath(), c.Item.Atlas))
                    .ToArray()
                : [];

            var fresh = new CachedValidationSnapshot
            {
                Validator = activeValidator,
                CachedAtUtc = now,
                OkfResult = okfResult,
                GraphValidation = graphValidation,
                AtlasFindings = atlasFindings
            };
            entry.Validation = fresh;
            return fresh;
        }
    }

    private string BuildGraphValidateJson(
        string knowledgeDir,
        string cacheState,
        KnowledgeGraphCacheEntry entry,
        int limit)
    {
        var graph = entry.Graph;
        var snapshot = GetOrComputeValidation(entry);
        var okfResult = snapshot.OkfResult;
        var graphValidation = snapshot.GraphValidation;

        var atlasFindings = snapshot.AtlasFindings
            .Take(limit)
            .Select(f => new
            {
                relative_path = f.RelativePath,
                code = f.Code,
                message = f.Message
            })
            .ToArray();

        var graphIssues = graphValidation.Issues
            .Take(limit)
            .Select(i => new
            {
                code = i.Code,
                message = i.Message,
                node_id = i.NodeId is not null ? i.NodeId.Value.AsDisplayString : null,
                from = i.Edge is not null ? i.Edge.Value.From.AsDisplayString : null,
                to = i.Edge is not null ? i.Edge.Value.To.AsDisplayString : null,
                edge_kind = i.Edge is not null ? i.Edge.Value.Edge.Kind.WireName : null
            })
            .ToArray();

        var prioritizedOkfFindings = okfResult.Findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.Code, StringComparer.Ordinal)
            .ThenBy(f => f.RelativePath, StringComparer.Ordinal)
            .Take(limit)
            .Select(f => new
            {
                relative_path = f.RelativePath,
                line = f.Line,
                severity = f.Severity.ToString().ToLowerInvariant(),
                code = f.Code,
                message = f.Message
            })
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            ok = okfResult.IsConformant && graphValidation.IsValid && snapshot.AtlasFindings.Length == 0,
            mode = "validate",
            cache = cacheState,
            knowledge_root = knowledgeDir,
            okf_version = okfResult.OkfVersion,
            conformant = okfResult.IsConformant,
            graph_valid = graphValidation.IsValid,
            files_checked = okfResult.FilesChecked,
            concepts = okfResult.ConceptCount,
            nodes = graph.NodeCount,
            edges = graph.EdgeCount,
            okf_errors = okfResult.ErrorCount,
            okf_warnings = okfResult.WarningCount,
            okf_info = okfResult.InfoCount,
            graph_issue_count = graphValidation.Issues.Length,
            atlas_issue_count = snapshot.AtlasFindings.Length,
            graph_issues = graphIssues,
            atlas_issues = atlasFindings,
            findings = prioritizedOkfFindings
        }, JsonNoNullsOptions);
    }

    private static string BuildGraphSliceJson(
        string knowledgeDir,
        string cacheState,
        Graph<BundleNodeId, BundleNode, BundleEdge> graph,
        string? conceptIdRaw,
        int hops,
        int limit)
    {
        if (string.IsNullOrWhiteSpace(conceptIdRaw))
            throw new ArgumentException("concept_id is required for mode=slice.");

        var seed = ConceptId.Parse(conceptIdRaw);
        var seedNodeId = BundleNodeId.NewConcept(seed.Value);
        if (!Graph.containsNode(seedNodeId, graph))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                mode = "slice",
                cache = cacheState,
                knowledge_root = knowledgeDir,
                seed = seed.Value,
                error = "concept_not_found_in_graph"
            }, JsonNoNullsOptions);
        }

        var slice = OkfBundleGraph.sliceNeighborhood(hops, seed, graph);
        var nodes = slice.Nodes
            .Take(limit)
            .Select(kv => ProjectNode(kv.Key, kv.Value))
            .ToArray();

        var edges = slice.Bindings
            .Take(limit)
            .Select(b => new
            {
                from = b.From.AsDisplayString,
                to = b.To.AsDisplayString,
                kind = b.Edge.Kind.WireName,
                field = b.Edge.FieldName?.Value,
                line = b.Edge.Line?.Value,
                raw_target = b.Edge.RawTarget
            })
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            ok = true,
            mode = "slice",
            cache = cacheState,
            knowledge_root = knowledgeDir,
            seed = seed.Value,
            hops,
            total_nodes = slice.NodeCount,
            total_edges = slice.EdgeCount,
            nodes,
            edges
        }, JsonNoNullsOptions);
    }

    private static string BuildGraphPathJson(
        string knowledgeDir,
        string cacheState,
        Graph<BundleNodeId, BundleNode, BundleEdge> graph,
        string? fromRaw,
        string? toRaw)
    {
        if (string.IsNullOrWhiteSpace(fromRaw) || string.IsNullOrWhiteSpace(toRaw))
            throw new ArgumentException("concept_id and target_id are required for mode=path.");

        var fromId = ConceptId.Parse(fromRaw);
        var toId = ConceptId.Parse(toRaw);
        var pathOpt = OkfBundleGraph.shortestConceptPath(fromId, toId, graph);
        if (pathOpt is null)
        {
            return JsonSerializer.Serialize(new
            {
                ok = true,
                mode = "path",
                cache = cacheState,
                knowledge_root = knowledgeDir,
                from = fromId.Value,
                to = toId.Value,
                found = false,
                length = 0,
                steps = Array.Empty<object>()
            }, JsonNoNullsOptions);
        }

        var steps = pathOpt.Value
            .Select(b => new
            {
                from = b.From.AsDisplayString,
                to = b.To.AsDisplayString,
                kind = b.Edge.Kind.WireName,
                field = b.Edge.FieldName?.Value,
                line = b.Edge.Line?.Value,
                raw_target = b.Edge.RawTarget
            })
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            ok = true,
            mode = "path",
            cache = cacheState,
            knowledge_root = knowledgeDir,
            from = fromId.Value,
            to = toId.Value,
            found = true,
            length = steps.Length,
            steps
        }, JsonNoNullsOptions);
    }

    private static string BuildGraphMermaidJson(
        string knowledgeDir,
        string cacheState,
        Graph<BundleNodeId, BundleNode, BundleEdge> graph,
        string? conceptIdRaw,
        int hops)
    {
        if (string.IsNullOrWhiteSpace(conceptIdRaw))
            throw new ArgumentException("concept_id is required for mode=mermaid.");

        var seed = ConceptId.Parse(conceptIdRaw);
        var seedNodeId = BundleNodeId.NewConcept(seed.Value);
        if (!Graph.containsNode(seedNodeId, graph))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                mode = "mermaid",
                cache = cacheState,
                knowledge_root = knowledgeDir,
                seed = seed.Value,
                error = "concept_not_found_in_graph"
            }, JsonNoNullsOptions);
        }

        var slice = OkfBundleGraph.sliceNeighborhood(hops, seed, graph);
        var mermaid = OkfBundleGraph.toMermaid(slice);

        return JsonSerializer.Serialize(new
        {
            ok = true,
            mode = "mermaid",
            cache = cacheState,
            knowledge_root = knowledgeDir,
            seed = seed.Value,
            hops,
            total_nodes = slice.NodeCount,
            total_edges = slice.EdgeCount,
            mermaid
        }, JsonNoNullsOptions);
    }

    private static string BuildGraphClosureJson(
        string knowledgeDir,
        string cacheState,
        Graph<BundleNodeId, BundleNode, BundleEdge> graph,
        string? conceptIdRaw,
        bool reverse,
        int limit)
    {
        var modeName = reverse ? "dependents" : "closure";
        if (string.IsNullOrWhiteSpace(conceptIdRaw))
            throw new ArgumentException($"concept_id is required for mode={modeName}.");

        var seed = ConceptId.Parse(conceptIdRaw);
        var seedNodeId = BundleNodeId.NewConcept(seed.Value);
        if (!Graph.containsNode(seedNodeId, graph))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                mode = modeName,
                cache = cacheState,
                knowledge_root = knowledgeDir,
                seed = seed.Value,
                error = "concept_not_found_in_graph"
            }, JsonNoNullsOptions);
        }

        var ordered = OkfBundleGraph.dependencyClosure(reverse, Array.Empty<BundleEdgeKind>(), seed, graph);
        var nodes = ordered
            .Take(limit)
            .Select((c, idx) =>
            {
                string? sortVal = null;
                if (c.Extensions is not null && c.Extensions.TryGetValue("sort", out var sObj) && sObj is string sStr)
                    sortVal = sStr;
                return new
                {
                    order = idx + 1,
                    id = c.Id.Value,
                    path = c.Id.ToRelativeFilePath(),
                    type = c.Kind.WireValue,
                    title = c.Title,
                    description = c.Description?.Value,
                    status = c.Status.ToString().ToLowerInvariant(),
                    domain = c.Atlas.Domain?.Value,
                    sort = sortVal,
                    contour = c.Atlas.Contour is not null ? c.Atlas.Contour.Value.WireValue : null
                };
            })
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            ok = true,
            mode = modeName,
            cache = cacheState,
            knowledge_root = knowledgeDir,
            seed = seed.Value,
            total_nodes = ordered.Length,
            returned = nodes.Length,
            nodes
        }, JsonNoNullsOptions);
    }

    private sealed record ProjectedNode(
        string id,
        string kind,
        string? type,
        string? title,
        string? contour,
        string? status,
        string? trust);

    private static ProjectedNode ProjectNode(BundleNodeId id, BundleNode node) =>
        node switch
        {
            BundleNode.Concept c => new ProjectedNode(
                id: id.AsDisplayString,
                kind: "concept",
                type: c.Item.Kind.WireValue,
                title: c.Item.Title,
                contour: c.Item.Atlas.Contour is not null ? c.Item.Atlas.Contour.Value.WireValue : null,
                status: c.Item.Status.ToString().ToLowerInvariant(),
                trust: c.Item.Trust.ToString()),
            BundleNode.Reserved => new ProjectedNode(id.AsDisplayString, "reserved", null, null, null, null, null),
            BundleNode.External => new ProjectedNode(id.AsDisplayString, "external", null, null, null, null, null),
            _ => new ProjectedNode(id.AsDisplayString, "missing", null, null, null, null, null)
        };

    private static FSharpOption<string> ToNonEmptyOption(string? value) =>
        string.IsNullOrWhiteSpace(value) ? FSharpOption<string>.None : FSharpOption<string>.Some(value.Trim());

    private object BuildValidationPayload(
        KnowledgeGraphCacheEntry entry,
        int limit,
        string? filterRelPath = null,
        bool includeWarnings = false)
    {
        var snapshot = GetOrComputeValidation(entry);
        var okfResult = snapshot.OkfResult;
        var graphValidation = snapshot.GraphValidation;

        var normFilter = string.IsNullOrWhiteSpace(filterRelPath)
            ? null
            : filterRelPath.Replace('\\', '/').TrimStart('/');
        ConceptId? filterConcept = normFilter is not null && ConceptId.TryParse(normFilter, out var cid)
            ? cid
            : null;
        var filterNodeId = filterConcept is not null ? BundleNodeId.NewConcept(filterConcept.Value.Value) : null;

        var atlasAll = normFilter is null
            ? snapshot.AtlasFindings
            : snapshot.AtlasFindings
                .Where(f => string.Equals(f.RelativePath, normFilter, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        var graphAll = graphValidation.Issues
            .Where(i => filterNodeId is null
                || (i.NodeId is not null && i.NodeId.Value.Equals(filterNodeId))
                || (i.Edge is not null && (i.Edge.Value.From.Equals(filterNodeId) || i.Edge.Value.To.Equals(filterNodeId))))
            .ToArray();

        var okfScoped = okfResult.Findings
            .Where(f => normFilter is null || string.Equals(f.RelativePath.Replace('\\', '/').TrimStart('/'), normFilter, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var okfErrors = okfScoped.Count(f => f.Severity == ValidationSeverity.Error);
        var okfWarnings = okfScoped.Count(f => f.Severity == ValidationSeverity.Warning);

        var okfDisplayed = okfScoped
            .Where(f => includeWarnings || f.Severity == ValidationSeverity.Error)
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.Code, StringComparer.Ordinal)
            .ThenBy(f => f.RelativePath, StringComparer.Ordinal)
            .Take(limit)
            .Select(f => new
            {
                relative_path = f.RelativePath,
                line = f.Line,
                severity = f.Severity.ToString().ToLowerInvariant(),
                code = f.Code,
                message = f.Message
            })
            .ToArray();

        return new
        {
            ok = okfErrors == 0 && graphAll.Length == 0 && atlasAll.Length == 0,
            okf_version = okfResult.OkfVersion,
            conformant = okfErrors == 0,
            graph_valid = graphAll.Length == 0,
            okf_errors = okfErrors,
            okf_warnings = okfWarnings,
            graph_issue_count = graphAll.Length,
            atlas_issue_count = atlasAll.Length,
            graph_issues = graphAll.Take(limit).Select(i => new
            {
                code = i.Code,
                message = i.Message,
                node_id = i.NodeId is not null ? i.NodeId.Value.AsDisplayString : null,
                from = i.Edge is not null ? i.Edge.Value.From.AsDisplayString : null,
                to = i.Edge is not null ? i.Edge.Value.To.AsDisplayString : null,
                edge_kind = i.Edge is not null ? i.Edge.Value.Edge.Kind.WireName : null
            }).ToArray(),
            atlas_issues = atlasAll.Take(limit).Select(f => new
            {
                relative_path = f.RelativePath,
                code = f.Code,
                message = f.Message
            }).ToArray(),
            errors = okfDisplayed
        };
    }

    internal string ListTypedKnowledgeFiles(
        string knowledgeDir,
        string searchDir,
        string? subdir,
        bool hubOnly,
        string? type,
        string? domain,
        string? world,
        string? contour,
        string? layer,
        string? scope,
        string? project,
        string? status,
        string? trust,
        string? epistemic,
        string? edgeKind,
        string? connectedTo,
        string? query,
        bool validate,
        bool includeWarnings,
        int limit,
        IReadOnlyDictionary<string, string>? where = null,
        bool includeFields = false,
        JsonElement? whereJson = null,
        IReadOnlyList<string>? allowedRoots = null,
        bool conceptsOnly = false)
    {
        var clampedLimit = Math.Clamp(limit, 1, 500);
        var parsedWhereFilter = ConceptFilterParser.ParseOptional(whereJson)
            ?? ConceptFilterParser.FromStringMap(where);

        var hasGraphQuery = conceptsOnly
            || !string.IsNullOrWhiteSpace(type)
            || !string.IsNullOrWhiteSpace(domain)
            || !string.IsNullOrWhiteSpace(world)
            || !string.IsNullOrWhiteSpace(contour)
            || !string.IsNullOrWhiteSpace(layer)
            || !string.IsNullOrWhiteSpace(scope)
            || !string.IsNullOrWhiteSpace(project)
            || !string.IsNullOrWhiteSpace(status)
            || !string.IsNullOrWhiteSpace(trust)
            || !string.IsNullOrWhiteSpace(epistemic)
            || !string.IsNullOrWhiteSpace(edgeKind)
            || !string.IsNullOrWhiteSpace(connectedTo)
            || !string.IsNullOrWhiteSpace(query)
            || parsedWhereFilter is not null;

        var (entry, cacheState) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
        var graph = entry.Graph;

        if (hasGraphQuery)
        {
            var clauses = new List<ConceptFilter>();

            if (!string.IsNullOrWhiteSpace(type))
            {
                var k = ConceptKindModule.parse(type);
                if (k is not null)
                    clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewKind(k.Value)));
            }
            if (!string.IsNullOrWhiteSpace(domain))
                clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewDomain(domain.Trim())));
            if (!string.IsNullOrWhiteSpace(world))
            {
                var w = WorldRefModule.parse(world);
                if (w is not null)
                    clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewWorld(w.Value)));
            }
            if (!string.IsNullOrWhiteSpace(contour))
            {
                var c = ContourModule.parse(contour);
                if (c is not null)
                    clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewContour(c.Value)));
            }
            if (!string.IsNullOrWhiteSpace(layer))
            {
                var l = MemoryLayerModule.parse(layer);
                if (l is not null)
                    clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewLayer(l.Value)));
            }
            if (!string.IsNullOrWhiteSpace(scope))
                clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewScope(ScopeId.NewScopeId(scope.Trim()))));
            if (!string.IsNullOrWhiteSpace(project))
                clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewProject(project.Trim())));
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<LifecycleStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
                    throw new ArgumentException($"Unsupported status '{status}'. Expected stable | draft | deprecated | unknown.");
                clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewStatus(parsedStatus)));
            }
            if (!string.IsNullOrWhiteSpace(trust))
            {
                var normTrust = trust.Trim().Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
                if (!Enum.TryParse<TrustTier>(normTrust, ignoreCase: true, out var parsedTrust))
                    throw new ArgumentException($"Unsupported trust '{trust}'. Expected unverified | machine-confirmed | human-reviewed.");
                clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewTrust(parsedTrust)));
            }
            if (!string.IsNullOrWhiteSpace(epistemic))
            {
                var eb = EpistemicBasisModule.parse(epistemic);
                if (eb is not null)
                    clauses.Add(ConceptFilter.NewFacet(GraphFacet.NewEpistemic(eb.Value)));
            }
            if (parsedWhereFilter is not null)
                clauses.Add(parsedWhereFilter);

            var connectedOpt = FSharpOption<BundleNodeId>.None;
            if (!string.IsNullOrWhiteSpace(connectedTo))
            {
                var trimmedTarget = connectedTo.Trim();
                if (Uri.TryCreate(trimmedTarget, UriKind.Absolute, out var absUri) && !absUri.IsFile)
                {
                    connectedOpt = FSharpOption<BundleNodeId>.Some(BundleNodeId.NewExternal(absUri.OriginalString));
                }
                else
                {
                    var refRes = OkfBundleGraph.resolveConceptRef(FSharpOption<string>.None, trimmedTarget, entry.FileIndex);
                    if (refRes is ConceptRefResolution.Resolved resolvedTarget)
                    {
                        connectedOpt = FSharpOption<BundleNodeId>.Some(BundleNodeId.NewConcept(resolvedTarget.Item.Id.Value));
                    }
                    else if (refRes is ConceptRefResolution.Ambiguous ambiguousTarget)
                    {
                        var paths = string.Join(", ", ambiguousTarget.Item.Select(m => m.Id.ToRelativeFilePath()).Take(5));
                        throw new ArgumentException($"Ambiguous connected_to identifier '{trimmedTarget}' matched multiple nodes: {paths}. Specify path.");
                    }
                    else
                    {
                        connectedOpt = FSharpOption<BundleNodeId>.Some(BundleNodeId.NewConcept(ConceptId.Parse(trimmedTarget).Value));
                    }
                }
            }

            var edgeKindOpt = FSharpOption<BundleEdgeKind>.None;
            if (!string.IsNullOrWhiteSpace(edgeKind))
            {
                var parsedEdge = BundleEdgeKindModule.parse(edgeKind);
                if (parsedEdge is null)
                    throw new ArgumentException($"Unsupported edge_kind '{edgeKind}'.");
                edgeKindOpt = FSharpOption<BundleEdgeKind>.Some(parsedEdge.Value);
            }

            if (FSharpOption<BundleNodeId>.get_IsSome(connectedOpt))
                clauses.Add(ConceptFilter.NewConnectedTo(connectedOpt.Value, edgeKindOpt));
            else if (FSharpOption<BundleEdgeKind>.get_IsSome(edgeKindOpt))
                clauses.Add(ConceptFilter.NewEdgeKind(edgeKindOpt.Value));

            if (!string.IsNullOrWhiteSpace(subdir) && !hubOnly)
                clauses.Add(ConceptFilter.NewSubdir(subdir.Trim()));

            var combinedFilter = clauses.Count switch
            {
                0 => ConceptFilter.MatchAll,
                1 => clauses[0],
                _ => ConceptFilterModule.andAll(clauses)
            };

            var concepts = OkfBundleGraph.filterConceptsWithIndex(
                entry.FileIndex,
                combinedFilter,
                ToNonEmptyOption(query),
                graph);

            IEnumerable<ConceptNodeData> scopedConcepts = concepts;
            if (hubOnly)
                scopedConcepts = scopedConcepts.Where(c => !c.Id.Value.Contains('/'));
            if (allowedRoots is { Count: > 0 })
                scopedConcepts = scopedConcepts.Where(c => IsUnderAllowedRoots(c.Id.ToRelativeFilePath(), allowedRoots));

            var scopedList = scopedConcepts as IReadOnlyList<ConceptNodeData> ?? scopedConcepts.ToArray();

            var projected = scopedList
                .Take(clampedLimit)
                .Select(c =>
                {
                    var nid = BundleNodeId.NewConcept(c.Id.Value);
                    return new
                    {
                        id = c.Id.Value,
                        path = c.Id.ToRelativeFilePath(),
                        type = c.Kind.WireValue,
                        title = c.Title,
                        description = c.Description?.Value,
                        status = c.Status.ToString().ToLowerInvariant(),
                        trust = c.Trust.ToString(),
                        contour = c.Atlas.Contour is not null ? c.Atlas.Contour.Value.WireValue : null,
                        domain = c.Atlas.Domain?.Value,
                        world = c.Atlas.World is not null ? c.Atlas.World.Value.DottedId : null,
                        layer = c.Atlas.Layer is not null ? c.Atlas.Layer.Value.WireValue : null,
                        scope = c.Atlas.Scope is not null ? c.Atlas.Scope.Value.Value : null,
                        project = c.Atlas.Project?.Value,
                        epistemic = c.Atlas.Epistemic is not null ? c.Atlas.Epistemic.Value.Basis.WireValue : null,
                        tags = c.Tags,
                        fields = includeFields && c.Extensions is not null
                            ? c.Extensions.ToDictionary(kv => kv.Key, kv => NormalizeYamlForJson(kv.Value), StringComparer.Ordinal)
                            : null,
                        out_degree = Graph.outBindings(nid, graph).Count(b => !BundleEdgeKindModule.isFacetEdge(b.Edge.Kind)),
                        in_degree = Graph.inBindings(nid, graph).Count(b => !BundleEdgeKindModule.isFacetEdge(b.Edge.Kind))
                    };
                })
                .ToArray();

            var validationObj = validate ? BuildValidationPayload(entry, clampedLimit, includeWarnings: includeWarnings) : null;
            return JsonSerializer.Serialize(new
            {
                ok = true,
                path = searchDir,
                cache = cacheState,
                typed = true,
                total = scopedList.Count,
                returned = projected.Length,
                hub = hubOnly,
                files = projected,
                validation = validationObj
            }, JsonNoNullsOptions);
        }

        var option = hubOnly ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
        var baseLen = knowledgeDir.Length;
        var files = Directory.GetFiles(searchDir, "*", option)
            .Where(p => !p.Contains(RevisionsDirName, StringComparison.Ordinal))
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p =>
            {
                var rel = p.Substring(baseLen).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
                var info = new FileInfo(p);
                ConceptNodeData? conceptData = null;
                if (rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                    && ConceptId.TryParse(rel, out var cid))
                {
                    var nodeOpt = Graph.tryFindNode(BundleNodeId.NewConcept(cid.Value), graph);
                    if (nodeOpt is not null && nodeOpt.Value is BundleNode.Concept c)
                        conceptData = c.Item;
                }

                return new
                {
                    path = rel,
                    size_bytes = info.Length,
                    modified_utc = info.LastWriteTimeUtc.ToString("O"),
                    id = conceptData?.Id.Value,
                    type = conceptData?.Kind.WireValue,
                    title = conceptData?.Title,
                    description = conceptData?.Description?.Value,
                    status = conceptData is not null ? conceptData.Status.ToString().ToLowerInvariant() : null,
                    contour = conceptData?.Atlas.Contour is not null ? conceptData.Atlas.Contour.Value.WireValue : null,
                    domain = conceptData?.Atlas.Domain?.Value,
                    world = conceptData?.Atlas.World is not null ? conceptData.Atlas.World.Value.DottedId : null,
                    layer = conceptData?.Atlas.Layer is not null ? conceptData.Atlas.Layer.Value.WireValue : null,
                    scope = conceptData?.Atlas.Scope is not null ? conceptData.Atlas.Scope.Value.Value : null,
                    project = conceptData?.Atlas.Project?.Value
                };
            })
            .Where(item => allowedRoots is not { Count: > 0 } || IsUnderAllowedRoots(item.path, allowedRoots))
            .ToArray();

        var validationSummary = validate ? BuildValidationPayload(entry, clampedLimit, includeWarnings: includeWarnings) : null;
        return JsonSerializer.Serialize(new
        {
            ok = true,
            path = searchDir,
            cache = cacheState,
            files,
            total = files.Length,
            returned = files.Length,
            hub = hubOnly,
            validation = validationSummary
        }, JsonNoNullsOptions);
    }

    private static bool IsUnderAllowedRoots(string relativePath, IReadOnlyList<string> allowedRoots)
    {
        var rel = relativePath.Replace('\\', '/').TrimStart('/');
        foreach (var rawRoot in allowedRoots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot))
                continue;
            var root = rawRoot.Replace('\\', '/').Trim().TrimStart('/');
            while (root.StartsWith("./", StringComparison.Ordinal))
                root = root[2..];
            root = root.Trim('/');
            if (root is ".")
            {
                if (rel.Length > 0 && !rel.Contains('/'))
                    return true;
                continue;
            }
            if (rel.Equals(root, StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal object? TryBuildConceptGraphSummary(string knowledgeDir, string filePath)
    {
        if (!Directory.Exists(knowledgeDir))
            return null;

        var norm = filePath.Replace('\\', '/').TrimStart('/');
        if (!ConceptId.TryParse(norm, out var cid))
            return null;

        var (entry, _) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
        var graph = entry.Graph;
        var nid = BundleNodeId.NewConcept(cid.Value);
        if (!Graph.containsNode(nid, graph))
            return null;

        var connections = OkfBundleGraph.conceptConnections(cid, graph);
        var outgoing = connections.Item1
            .Select(b =>
            {
                var targetOpt = Graph.tryFindNode(b.To, graph);
                var targetConcept = targetOpt is not null && targetOpt.Value is BundleNode.Concept c ? c.Item : null;
                return new
                {
                    to = b.To.AsDisplayString,
                    to_kind = NodeKindOf(b.To),
                    kind = b.Edge.Kind.WireName,
                    field = b.Edge.FieldName?.Value,
                    to_type = targetConcept?.Kind.WireValue,
                    to_title = targetConcept?.Title
                };
            })
            .ToArray();

        var incoming = connections.Item2
            .Select(b =>
            {
                var srcOpt = Graph.tryFindNode(b.From, graph);
                var srcConcept = srcOpt is not null && srcOpt.Value is BundleNode.Concept c ? c.Item : null;
                return new
                {
                    from = b.From.AsDisplayString,
                    from_kind = NodeKindOf(b.From),
                    kind = b.Edge.Kind.WireName,
                    field = b.Edge.FieldName?.Value,
                    from_type = srcConcept?.Kind.WireValue,
                    from_title = srcConcept?.Title
                };
            })
            .ToArray();

        var validation = BuildValidationPayload(entry, 25, norm);
        return new
        {
            concept_id = cid.Value,
            outgoing,
            incoming,
            validation
        };
    }

    private static string NodeKindOf(BundleNodeId id) => id switch
    {
        BundleNodeId.Concept => "concept",
        BundleNodeId.Reserved => "reserved",
        BundleNodeId.External => "external",
        BundleNodeId.Missing => "missing",
        BundleNodeId.Facet => "facet",
        _ => "concept"
    };

    public string ValidateKnowledgeFile(string? knowledgePath, string filePath, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);
        if (!Directory.Exists(knowledgeDir))
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                file_path = filePath,
                error = "knowledge_dir_not_found"
            }, JsonOptions);
        }

        var (entry, cacheState) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
        var validation = BuildValidationPayload(entry, 50, filePath);
        return JsonSerializer.Serialize(new
        {
            ok = true,
            file_path = filePath,
            status = "OK",
            cache = cacheState,
            validation
        }, JsonOptions);
    }
}
