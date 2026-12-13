using System.Collections.Concurrent;
using System.Text.Json;
using AIGuiders.Platform.Modeling.Graphs;
using AgentNotes.Modeling;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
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
        BundleContent bundle,
        Graph<BundleNodeId, BundleNode, BundleEdge> graph,
        int limit,
        string? filterRelPath = null,
        bool includeWarnings = false)
    {
        var okfResult = _bundleValidator.Validate(bundle);
        var graphValidation = OkfBundleGraph.validate(graph);

        var normFilter = string.IsNullOrWhiteSpace(filterRelPath)
            ? null
            : filterRelPath.Replace('\\', '/').TrimStart('/');
        ConceptId? filterConcept = normFilter is not null && ConceptId.TryParse(normFilter, out var cid)
            ? cid
            : null;
        var filterNodeId = filterConcept is not null ? BundleNodeId.NewConcept(filterConcept.Value.Value) : null;

        var atlasAll = graph.Nodes.Values
            .OfType<BundleNode.Concept>()
            .Where(c => normFilter is null || string.Equals(c.Item.Id.ToRelativeFilePath(), normFilter, StringComparison.OrdinalIgnoreCase))
            .SelectMany(c => AtlasValidation.validateContourLocation(c.Item.Id.ToRelativeFilePath(), c.Item.Atlas))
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
                edge_kind = i.Edge is not null ? i.Edge.Value.Edge.Kind.ToString() : null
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
        bool includeFields = false)
    {
        var clampedLimit = Math.Clamp(limit, 1, 500);
        var hasGraphQuery = !string.IsNullOrWhiteSpace(type)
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
            || (where is not null && where.Count > 0);

        var (entry, cacheState) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
        var graph = entry.Graph;

        if (hasGraphQuery)
        {
            var facets = new List<GraphFacet>();

            if (!string.IsNullOrWhiteSpace(type))
            {
                var k = ConceptKindModule.parse(type);
                if (k is not null)
                    facets.Add(GraphFacet.NewKind(k.Value));
            }
            if (!string.IsNullOrWhiteSpace(domain))
                facets.Add(GraphFacet.NewDomain(domain.Trim()));
            if (!string.IsNullOrWhiteSpace(world))
            {
                var w = WorldRefModule.parse(world);
                if (w is not null)
                    facets.Add(GraphFacet.NewWorld(w.Value));
            }
            if (!string.IsNullOrWhiteSpace(contour))
            {
                var c = ContourModule.parse(contour);
                if (c is not null)
                    facets.Add(GraphFacet.NewContour(c.Value));
            }
            if (!string.IsNullOrWhiteSpace(layer))
            {
                var l = MemoryLayerModule.parse(layer);
                if (l is not null)
                    facets.Add(GraphFacet.NewLayer(l.Value));
            }
            if (!string.IsNullOrWhiteSpace(scope))
                facets.Add(GraphFacet.NewScope(ScopeId.NewScopeId(scope.Trim())));
            if (!string.IsNullOrWhiteSpace(project))
                facets.Add(GraphFacet.NewProject(project.Trim()));
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<LifecycleStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
                    throw new ArgumentException($"Unsupported status '{status}'. Expected stable | draft | deprecated | unknown.");
                facets.Add(GraphFacet.NewStatus(parsedStatus));
            }
            if (!string.IsNullOrWhiteSpace(trust))
            {
                var normTrust = trust.Trim().Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
                if (!Enum.TryParse<TrustTier>(normTrust, ignoreCase: true, out var parsedTrust))
                    throw new ArgumentException($"Unsupported trust '{trust}'. Expected unverified | machine-confirmed | human-reviewed.");
                facets.Add(GraphFacet.NewTrust(parsedTrust));
            }
            if (!string.IsNullOrWhiteSpace(epistemic))
            {
                var eb = EpistemicBasisModule.parse(epistemic);
                if (eb is not null)
                    facets.Add(GraphFacet.NewEpistemic(eb.Value));
            }
            if (where is not null)
            {
                foreach (var kv in where)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        facets.Add(GraphFacet.NewField(kv.Key.Trim(), kv.Value.Trim()));
                }
            }

            var connectedOpt = FSharpOption<BundleNodeId>.None;
            if (!string.IsNullOrWhiteSpace(connectedTo))
            {
                var trimmedTarget = connectedTo.Trim();
                if (Uri.TryCreate(trimmedTarget, UriKind.Absolute, out var absUri) && !absUri.IsFile)
                    connectedOpt = FSharpOption<BundleNodeId>.Some(BundleNodeId.NewExternal(absUri.OriginalString));
                else
                    connectedOpt = FSharpOption<BundleNodeId>.Some(BundleNodeId.NewConcept(ConceptId.Parse(trimmedTarget).Value));
            }

            var edgeKindOpt = FSharpOption<BundleEdgeKind>.None;
            if (!string.IsNullOrWhiteSpace(edgeKind))
            {
                var parsedEdge = BundleEdgeKindModule.parse(edgeKind);
                if (parsedEdge is null)
                    throw new ArgumentException($"Unsupported edge_kind '{edgeKind}'.");
                edgeKindOpt = FSharpOption<BundleEdgeKind>.Some(parsedEdge.Value);
            }

            var concepts = OkfBundleGraph.projectConcepts(
                ListModule.OfSeq(facets),
                connectedOpt,
                edgeKindOpt,
                ToNonEmptyOption(subdir),
                ToNonEmptyOption(query),
                graph);

            var projected = concepts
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
                        fields = includeFields && c.Extensions is not null
                            ? c.Extensions.ToDictionary(kv => kv.Key, kv => NormalizeYamlForJson(kv.Value), StringComparer.Ordinal)
                            : null,
                        out_degree = Graph.outBindings(nid, graph).Count(b => !BundleEdgeKindModule.isFacetEdge(b.Edge.Kind)),
                        in_degree = Graph.inBindings(nid, graph).Count(b => !BundleEdgeKindModule.isFacetEdge(b.Edge.Kind))
                    };
                })
                .ToArray();

            var validationObj = validate ? BuildValidationPayload(entry.Bundle, graph, clampedLimit, includeWarnings: includeWarnings) : null;
            return JsonSerializer.Serialize(new
            {
                path = searchDir,
                cache = cacheState,
                typed = true,
                total = concepts.Length,
                returned = projected.Length,
                hub = false,
                files = projected,
                validation = validationObj
            }, JsonOptions);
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
            .ToArray();

        var validationSummary = validate ? BuildValidationPayload(entry.Bundle, graph, clampedLimit, includeWarnings: includeWarnings) : null;
        return JsonSerializer.Serialize(new
        {
            path = searchDir,
            cache = cacheState,
            files,
            total = files.Length,
            hub = hubOnly,
            validation = validationSummary
        }, JsonOptions);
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
                    kind = b.Edge.Kind.ToString(),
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
                    kind = b.Edge.Kind.ToString(),
                    field = b.Edge.FieldName?.Value,
                    from_type = srcConcept?.Kind.WireValue,
                    from_title = srcConcept?.Title
                };
            })
            .ToArray();

        var validation = BuildValidationPayload(entry.Bundle, graph, 25, norm);
        return new
        {
            concept_id = cid.Value,
            outgoing,
            incoming,
            validation
        };
    }

    public string ValidateKnowledgeFile(string? knowledgePath, string filePath, string? knowledgeRootId = null)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeDir = Path.GetFullPath(Path.Combine(root, KnowledgeDirName));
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
        var validation = BuildValidationPayload(entry.Bundle, entry.Graph, 50, filePath);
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
