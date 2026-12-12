using System.Collections.Concurrent;
using System.Text.Json;
using AIGuiders.Platform.Modeling.Graphs;
using AgentNotes.Modeling;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

public sealed partial class NotesStorage
{
    private sealed record KnowledgeGraphCacheEntry(
        string Stamp,
        BundleContent Bundle,
        Graph<BundleNodeId, BundleNode, BundleEdge> Graph);

    private static readonly ConcurrentDictionary<string, KnowledgeGraphCacheEntry> KnowledgeGraphCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static void InvalidateKnowledgeGraphCache(string knowledgeDirAbsolute)
    {
        if (string.IsNullOrWhiteSpace(knowledgeDirAbsolute))
            return;

        var root = Path.GetFullPath(knowledgeDirAbsolute);
        KnowledgeGraphCache.TryRemove(root, out _);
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
        var knowledgeDir = Path.GetFullPath(Path.Combine(root, KnowledgeDirName));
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
        var bundle = entry.Bundle;
        var graph = entry.Graph;

        return normalizedMode switch
        {
            "validate" => BuildGraphValidateJson(knowledgeDir, cacheState, bundle, graph, clampedLimit),
            "slice" => BuildGraphSliceJson(knowledgeDir, cacheState, graph, conceptId, clampedHops, clampedLimit),
            "path" => BuildGraphPathJson(knowledgeDir, cacheState, graph, conceptId, targetId),
            "mermaid" => BuildGraphMermaidJson(knowledgeDir, cacheState, graph, conceptId, clampedHops),
            _ => throw new ArgumentException($"Unsupported knowledge_graph mode '{mode}'. Expected validate | slice | path | mermaid.")
        };
    }

    private (KnowledgeGraphCacheEntry Entry, string CacheState) GetOrBuildKnowledgeGraph(string knowledgeDir, bool refresh)
    {
        var stamp = ComputeKnowledgeStamp(knowledgeDir);
        if (!refresh
            && KnowledgeGraphCache.TryGetValue(knowledgeDir, out var cached)
            && string.Equals(cached.Stamp, stamp, StringComparison.Ordinal))
        {
            return (cached, "hit");
        }

        var cacheState = refresh ? "refresh" : "miss";
        var bundle = BundleContent.LoadFromDirectory(knowledgeDir);
        var graph = OkfBundleGraph.build(_conceptReader, bundle);
        var fresh = new KnowledgeGraphCacheEntry(stamp, bundle, graph);
        KnowledgeGraphCache[knowledgeDir] = fresh;
        return (fresh, cacheState);
    }

    private static string ComputeKnowledgeStamp(string knowledgeDir)
    {
        var count = 0;
        var maxTicks = 0L;
        foreach (var path in Directory.EnumerateFiles(knowledgeDir, "*.md", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(knowledgeDir, path);
            if (rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                .Any(seg => seg.StartsWith('.')))
            {
                continue;
            }

            count++;
            var ticks = File.GetLastWriteTimeUtc(path).Ticks;
            if (ticks > maxTicks)
                maxTicks = ticks;
        }

        return $"{count}:{maxTicks}";
    }

    private string BuildGraphValidateJson(
        string knowledgeDir,
        string cacheState,
        BundleContent bundle,
        Graph<BundleNodeId, BundleNode, BundleEdge> graph,
        int limit)
    {
        var okfResult = _bundleValidator.Validate(bundle);
        var graphValidation = OkfBundleGraph.validate(graph);

        var atlasFindings = graph.Nodes.Values
            .OfType<BundleNode.Concept>()
            .SelectMany(c => AtlasValidation.validateContourLocation(c.Item.Id.ToRelativeFilePath(), c.Item.Atlas))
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
                edge_kind = i.Edge is not null ? i.Edge.Value.Edge.Kind.ToString() : null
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
            ok = okfResult.IsConformant && graphValidation.IsValid && atlasFindings.Length == 0,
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
            atlas_issue_count = atlasFindings.Length,
            graph_issues = graphIssues,
            atlas_issues = atlasFindings,
            findings = prioritizedOkfFindings
        }, JsonOptions);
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
            }, JsonOptions);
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
                kind = b.Edge.Kind.ToString(),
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
        }, JsonOptions);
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
            }, JsonOptions);
        }

        var steps = pathOpt.Value
            .Select(b => new
            {
                from = b.From.AsDisplayString,
                to = b.To.AsDisplayString,
                kind = b.Edge.Kind.ToString(),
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
        }, JsonOptions);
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
            }, JsonOptions);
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
            nodes = slice.NodeCount,
            edges = slice.EdgeCount,
            mermaid
        }, JsonOptions);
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
                type: c.Item.Type,
                title: c.Item.Title,
                contour: c.Item.Atlas.Contour is not null ? c.Item.Atlas.Contour.Value.WireValue : null,
                status: c.Item.Status.ToString().ToLowerInvariant(),
                trust: c.Item.Trust.ToString()),
            BundleNode.Reserved => new ProjectedNode(id.AsDisplayString, "reserved", null, null, null, null, null),
            BundleNode.External => new ProjectedNode(id.AsDisplayString, "external", null, null, null, null, null),
            _ => new ProjectedNode(id.AsDisplayString, "missing", null, null, null, null, null)
        };
}
