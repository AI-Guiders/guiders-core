using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIGuiders.Platform.Modeling.Graphs;
using AgentNotes.Modeling;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

public sealed record ConceptAddRequest(
    string Type,
    string Title,
    string? Description = null,
    string? Status = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyDictionary<string, object?>? Fields = null,
    string? Body = null,
    string? Path = null,
    string? Dir = null,
    string? Slug = null,
    string? KnowledgePath = null,
    string? KnowledgeRootId = null);

public sealed record ConceptUpdateRequest(
    string? Path = null,
    string? Id = null,
    IReadOnlyDictionary<string, string>? Where = null,
    IReadOnlyDictionary<string, object?>? Set = null,
    IReadOnlyDictionary<string, object?>? Add = null,
    IReadOnlyDictionary<string, object?>? Remove = null,
    string? SectionId = null,
    string? SectionContent = null,
    bool DeleteSection = false,
    string? Body = null,
    string? AppendBody = null,
    string? MoveTo = null,
    string? Heading = null,
    string? InsertAfterHeading = null,
    string? KnowledgePath = null,
    string? KnowledgeRootId = null,
    JsonElement? WhereJson = null);

public sealed partial class NotesStorage
{
    private static readonly Regex SlugUnsafeRegex = new(@"[^a-z0-9\-]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MultiDashRegex = new(@"-{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TemplateTokenRegex = new(@"\{(?<key>[a-zA-Z0-9_]+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string AddConcept(ConceptAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Type))
            throw new ArgumentException("type is required.");
        if (string.IsNullOrWhiteSpace(request.Title))
            throw new ArgumentException("title is required.");

        var root = ResolveKnowledgeRootForWrite(request.KnowledgePath, request.KnowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);

        var typeTrimmed = request.Type.Trim();
        var (entry, _) = Directory.Exists(knowledgeDir)
            ? GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false)
            : (null!, "none");
        var graph = entry?.Graph;

        var fields = request.Fields is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(request.Fields, StringComparer.Ordinal);

        var relativePath = ResolvePathForNewConcept(request, typeTrimmed, fields, graph, entry?.FileIndex);
        var fullPath = GetKnowledgeFilePathFromRoot(root, relativePath);
        if (File.Exists(fullPath))
            throw new InvalidOperationException($"Concept already exists at '{relativePath}'. Use okf_update to modify it.");

        EnsureGitCleanForWrite(root, fullPath, relativePath);

        var fm = new Frontmatter
        {
            Type = typeTrimmed,
            Title = request.Title.Trim(),
            Description = NormalizeNonEmpty(request.Description),
            Status = NormalizeNonEmpty(request.Status) ?? "draft",
            Tags = request.Tags is { Count: > 0 } ? request.Tags.ToArray() : null,
            Extensions = fields.Count > 0 ? fields : null
        };

        var bodyText = string.IsNullOrWhiteSpace(request.Body)
            ? ""
            : request.Body.TrimStart('\r', '\n');
        var doc = _conceptReader.Read(bodyText, ConceptId.Parse(relativePath))
            .WithFrontmatter(fm);
        var serialized = _conceptReader.Write(doc);
        if (!serialized.EndsWith('\n'))
            serialized += "\n";

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, serialized, Utf8NoBom);
        InvalidateKnowledgeTagIndex(root, relativePath);
        GitCommitKnowledge(root, fullPath, $"add {typeTrimmed.ToLowerInvariant()}");

        var (afterEntry, _) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
        var validation = BuildValidationPayload(afterEntry, 25, relativePath);
        return JsonSerializer.Serialize(new
        {
            ok = true,
            operation = "add",
            path = relativePath,
            id = ConceptId.Parse(relativePath).Value,
            type = typeTrimmed,
            validation
        }, JsonNoNullsOptions);
    }

    public string GetConcept(
        string? knowledgePath,
        string? pathOrId = null,
        IReadOnlyDictionary<string, string>? where = null,
        string mode = "outline",
        string? section = null,
        string? targetPathOrId = null,
        int hops = 1,
        int previewLines = 5,
        int? offset = null,
        int? limit = null,
        string? knowledgeRootId = null,
        JsonElement? whereJson = null,
        bool jsonEnvelope = false)
    {
        var root = ResolveKnowledgeRoot(knowledgePath, knowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);
        var resolvedPath = ResolveExistingConceptPath(knowledgeDir, pathOrId, where, whereJson);

        var normalizedMode = string.IsNullOrWhiteSpace(mode) ? "outline" : mode.Trim().ToLowerInvariant();
        if (normalizedMode == "outline" && string.IsNullOrWhiteSpace(section) && offset is null && limit is null)
            return OutlineKnowledgeFile(knowledgePath, resolvedPath, previewLines, knowledgeRootId);

        if (normalizedMode is "slice" or "path" or "mermaid" or "closure" or "dependents")
        {
            string? resolvedTarget = null;
            if (normalizedMode == "path")
                resolvedTarget = ResolveExistingConceptPath(knowledgeDir, targetPathOrId, null);
            return QueryKnowledgeGraph(knowledgePath, normalizedMode, resolvedPath, resolvedTarget, hops, limit ?? 200, refresh: false, knowledgeRootId);
        }

        var content = !string.IsNullOrWhiteSpace(section)
            ? ReadKnowledgeFile(knowledgePath, resolvedPath, knowledgeRootId: knowledgeRootId, section: section)
            : ReadKnowledgeFile(knowledgePath, resolvedPath, offset, limit, knowledgeRootId);

        if (!jsonEnvelope)
            return content;

        var normPath = resolvedPath.Replace('\\', '/').TrimStart('/');
        var conceptId = ConceptId.TryParse(normPath, out var cid) ? cid.Value : null;
        return JsonSerializer.Serialize(new
        {
            ok = true,
            mode = !string.IsNullOrWhiteSpace(section) ? "section" : "full",
            path = normPath,
            id = conceptId,
            section = NormalizeNonEmpty(section),
            offset,
            limit,
            content
        }, JsonNoNullsOptions);
    }

    public string UpdateConcept(ConceptUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var root = ResolveKnowledgeRootForWrite(request.KnowledgePath, request.KnowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);

        var resolvedPath = ResolveExistingConceptPath(
            knowledgeDir,
            !string.IsNullOrWhiteSpace(request.Path) ? request.Path : request.Id,
            request.Where,
            request.WhereJson);

        var fullPath = GetKnowledgeFilePathFromRoot(root, resolvedPath);
        EnsureGitCleanForWrite(root, fullPath, resolvedPath);

        var original = File.ReadAllText(fullPath, Encoding.UTF8);
        var workingText = original;

        if (!string.IsNullOrWhiteSpace(request.Body))
        {
            var existingDoc = _conceptReader.Read(workingText);
            var bodyDoc = _conceptReader.Read(request.Body.TrimStart('\r', '\n'));
            if (existingDoc.Frontmatter is not null)
                bodyDoc = bodyDoc.WithFrontmatter(existingDoc.Frontmatter);
            workingText = _conceptReader.Write(bodyDoc);
        }

        if (!string.IsNullOrWhiteSpace(request.SectionId))
        {
            if (request.DeleteSection)
            {
                workingText = RemoveSectionBlock(workingText, request.SectionId);
            }
            else
            {
                if (request.SectionContent is null)
                    throw new ArgumentException("section_content is required when section_id is provided (unless delete_section=true).");
                workingText = SectionMarkup.UpsertBlock(workingText, request.SectionId, request.SectionContent);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Heading) || request.InsertAfterHeading is not null)
        {
            if (!string.IsNullOrWhiteSpace(request.SectionId))
                throw new ArgumentException(
                    "Use either section_id (marker blocks <!-- section:id -->) or heading/insert_after_heading (Markdown headings), not both.");

            if (request.InsertAfterHeading is not null)
            {
                if (request.DeleteSection)
                    throw new ArgumentException("delete_section cannot be combined with insert_after_heading.");
                if (!string.IsNullOrWhiteSpace(request.Heading))
                    throw new ArgumentException("Use either heading (update/delete) or insert_after_heading, not both.");
                if (request.SectionContent is null)
                    throw new ArgumentException("section_content is required with insert_after_heading.");
                workingText = InsertSectionAfterHeading(workingText, request.InsertAfterHeading, request.SectionContent);
            }
            else if (request.DeleteSection)
            {
                if (request.SectionContent is not null)
                    throw new ArgumentException("section_content must be null when delete_section=true.");
                workingText = DeleteHeadingBranch(workingText, request.Heading!);
            }
            else
            {
                if (request.SectionContent is null)
                    throw new ArgumentException("section_content is required with heading (unless delete_section=true).");
                workingText = ReplaceSectionUnderHeading(workingText, request.Heading!, request.SectionContent);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.AppendBody))
        {
            var sep = workingText.Length > 0 && !workingText.EndsWith('\n') ? "\n" : "";
            workingText = workingText + sep + request.AppendBody.TrimStart('\r', '\n');
        }

        var doc = _conceptReader.Read(workingText, ConceptId.Parse(resolvedPath));
        var fm = doc.Frontmatter ?? new Frontmatter();
        var fmChanged = false;

        if (request.Set is { Count: > 0 })
        {
            fm = ApplySetMap(fm, request.Set);
            fmChanged = true;
        }

        if (request.Add is { Count: > 0 })
        {
            fm = ApplyAddMap(fm, request.Add);
            fmChanged = true;
        }

        if (request.Remove is { Count: > 0 })
        {
            fm = ApplyRemoveMap(fm, request.Remove);
            fmChanged = true;
        }

        if (fmChanged)
            doc = doc.WithFrontmatter(fm);

        var nextText = fmChanged ? _conceptReader.Write(doc) : workingText;
        if (!nextText.EndsWith('\n'))
            nextText += "\n";

        var targetRelPath = string.IsNullOrWhiteSpace(request.MoveTo)
            ? resolvedPath
            : NormalizeKnowledgePathInput(request.MoveTo);

        var targetFullPath = GetKnowledgeFilePathFromRoot(root, targetRelPath);
        var moved = !string.Equals(targetRelPath, resolvedPath, StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<MoveReferenceRewrite> pendingRewrites = [];
        if (moved)
        {
            if (File.Exists(targetFullPath))
                throw new InvalidOperationException($"Cannot move '{resolvedPath}' to '{targetRelPath}': destination already exists.");
            EnsureGitCleanForWrite(root, targetFullPath, targetRelPath);
            pendingRewrites = CollectMoveReferenceRewrites(knowledgeDir, resolvedPath, targetRelPath);
            foreach (var rewrite in pendingRewrites)
                EnsureGitCleanForWrite(root, GetKnowledgeFilePathFromRoot(root, rewrite.RelativePath), rewrite.RelativePath);
            nextText = RewriteMovedBodyLinks(nextText, resolvedPath, targetRelPath);
        }

        var targetDir = Path.GetDirectoryName(targetFullPath);
        if (!string.IsNullOrWhiteSpace(targetDir))
            Directory.CreateDirectory(targetDir);
        File.WriteAllText(targetFullPath, nextText, Utf8NoBom);

        if (moved)
        {
            File.Delete(fullPath);
            InvalidateKnowledgeTagIndex(root, resolvedPath, targetRelPath);
            GitCommitKnowledge(root, fullPath, $"move remove {resolvedPath}");
            GitCommitKnowledge(root, targetFullPath, $"move add {targetRelPath}");
            ApplyMoveReferenceRewrites(root, pendingRewrites);
        }
        else
        {
            InvalidateKnowledgeTagIndex(root, targetRelPath);
            GitCommitKnowledge(root, targetFullPath, "update");
        }

        var (afterEntry, _) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
        var validation = BuildValidationPayload(afterEntry, 25, targetRelPath);
        return JsonSerializer.Serialize(new
        {
            ok = true,
            operation = moved ? "move+update" : "update",
            path = targetRelPath,
            previous_path = moved ? resolvedPath : null,
            id = ConceptId.Parse(targetRelPath).Value,
            rewritten_references = moved
                ? pendingRewrites.Select(rewrite => new
                {
                    path = rewrite.RelativePath,
                    frontmatter = rewrite.FrontmatterReplacements,
                    links = rewrite.LinkReplacements,
                }).ToArray()
                : null,
            validation
        }, JsonNoNullsOptions);
    }

    public string DeleteConcept(
        string? knowledgePath,
        string? pathOrId = null,
        IReadOnlyDictionary<string, string>? where = null,
        bool force = false,
        string? knowledgeRootId = null,
        JsonElement? whereJson = null)
    {
        var root = ResolveKnowledgeRootForWrite(knowledgePath, knowledgeRootId);
        var knowledgeDir = ResolveBundleDir(root);
        var resolvedPath = ResolveExistingConceptPath(knowledgeDir, pathOrId, where, whereJson);
        var fullPath = GetKnowledgeFilePathFromRoot(root, resolvedPath);

        if (!force && Directory.Exists(knowledgeDir))
        {
            var (entry, _) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
            var cid = ConceptId.Parse(resolvedPath);
            var nodeId = BundleNodeId.NewConcept(cid.Value);
            if (Graph.containsNode(nodeId, entry.Graph))
            {
                var incoming = OkfBundleGraph.conceptConnections(cid, entry.Graph).Item2
                    .Select(b => $"{b.From.AsDisplayString} --({b.Edge.Kind.WireName})-->")
                    .Distinct(StringComparer.Ordinal)
                    .Take(10)
                    .ToArray();
                if (incoming.Length > 0)
                {
                    throw new InvalidOperationException(
                        $"Refusing to delete '{resolvedPath}' because {incoming.Length}+ graph node(s) reference it ({string.Join(", ", incoming)}). Pass force=true to delete anyway.");
                }
            }
        }

        EnsureGitCleanForWrite(root, fullPath, resolvedPath);
        var deletedId = ConceptId.TryParse(resolvedPath, out var delCid) ? delCid.Value : null;
        if (!File.Exists(fullPath))
            return JsonSerializer.Serialize(new { ok = true, operation = "delete", status = "NO_CHANGES", path = resolvedPath, id = deletedId }, JsonNoNullsOptions);

        File.Delete(fullPath);
        InvalidateKnowledgeTagIndex(root, resolvedPath);
        GitCommitKnowledge(root, fullPath, "delete");
        return JsonSerializer.Serialize(new { ok = true, operation = "delete", path = resolvedPath, id = deletedId }, JsonNoNullsOptions);
    }

    private string ResolveExistingConceptPath(
        string knowledgeDir,
        string? pathOrId,
        IReadOnlyDictionary<string, string>? where,
        JsonElement? whereJson = null)
    {
        if (!string.IsNullOrWhiteSpace(pathOrId))
        {
            var normalized = NormalizeKnowledgePathInput(pathOrId);
            if (Directory.Exists(knowledgeDir))
            {
                var (entry, _) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);

                var fileHit = OkfBundleGraph.tryFindFileInIndex(normalized, entry.FileIndex);
                if (fileHit is not null)
                    return fileHit.Value;

                var resolution = OkfBundleGraph.resolveConceptRef(FSharpOption<string>.None, pathOrId.Trim(), entry.FileIndex);
                if (resolution is ConceptRefResolution.Resolved resolved)
                    return resolved.Item.Id.ToRelativeFilePath();
                if (resolution is ConceptRefResolution.Ambiguous ambiguous)
                {
                    var paths = string.Join(", ", ambiguous.Item.Select(m => m.Id.ToRelativeFilePath()).Take(5));
                    throw new ArgumentException($"Ambiguous concept identifier '{pathOrId}' matched multiple nodes: {paths}. Specify path or where.");
                }
            }

            throw new FileNotFoundException($"OKF concept not found for '{pathOrId}'.", normalized);
        }

        var parsedFilter = ConceptFilterParser.ParseOptional(whereJson)
            ?? ConceptFilterParser.FromStringMap(where);

        if (parsedFilter is not null)
        {
            if (!Directory.Exists(knowledgeDir))
                throw new DirectoryNotFoundException($"OKF bundle directory not found: '{knowledgeDir}'.");

            var (entry, _) = GetOrBuildKnowledgeGraph(knowledgeDir, refresh: false);
            var matches = OkfBundleGraph.filterConceptsWithIndex(
                entry.FileIndex,
                parsedFilter,
                FSharpOption<string>.None,
                entry.Graph).ToArray();

            if (matches.Length == 1)
                return matches[0].Id.ToRelativeFilePath();
            if (matches.Length == 0)
                throw new FileNotFoundException("No concept matched the given where criteria.");

            var sample = string.Join(", ", matches.Select(m => m.Id.ToRelativeFilePath()).Take(5));
            throw new ArgumentException($"Multiple concepts ({matches.Length}) matched where criteria: {sample}. Narrow the filter or specify path.");
        }

        throw new ArgumentException("Either path/id or where is required.");
    }

    private string ResolvePathForNewConcept(
        ConceptAddRequest request,
        string typeName,
        IReadOnlyDictionary<string, object?> fields,
        Graph<BundleNodeId, BundleNode, BundleEdge>? graph,
        Graph<FileIndexNodeId, FileIndexNode, FileIndexEdge>? fileIndex)
    {
        if (!string.IsNullOrWhiteSpace(request.Path))
        {
            var explicitPath = NormalizeKnowledgePathInput(request.Path);
            if (!explicitPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                explicitPath += ".md";
            return explicitPath;
        }

        var typeLower = typeName.Trim().ToLowerInvariant();
        var primaryFieldSlug = fields.TryGetValue(typeLower, out var idObj) && idObj is string idStr && !string.IsNullOrWhiteSpace(idStr)
            ? idStr.Trim()
            : null;
        var slug = NormalizeNonEmpty(request.Slug) ?? primaryFieldSlug ?? Slugify(request.Title);

        if (!string.IsNullOrWhiteSpace(request.Dir))
        {
            var cleanDir = NormalizeKnowledgePathInput(request.Dir).TrimEnd('/');
            return string.IsNullOrEmpty(cleanDir) ? $"{slug}.md" : $"{cleanDir}/{slug}.md";
        }

        // Self-describing OKF: inspect Template nodes in graph for target_type / for_type + path_pattern
        if (graph is not null)
        {
            var template = graph.Nodes.Values
                .OfType<BundleNode.Concept>()
                .Select(n => n.Item)
                .FirstOrDefault(c => c.Kind.IsTemplate && c.Extensions is not null
                    && ((c.Extensions.TryGetValue("target_type", out var tt) && tt is string tts && string.Equals(tts.Trim(), typeName, StringComparison.OrdinalIgnoreCase))
                        || (c.Extensions.TryGetValue("for_type", out var ft) && ft is string fts && string.Equals(fts.Trim(), typeName, StringComparison.OrdinalIgnoreCase))));

            if (template is not null
                && template.Extensions!.TryGetValue("path_pattern", out var patObj)
                && patObj is string pattern
                && !string.IsNullOrWhiteSpace(pattern))
            {
                var resolved = ExpandTemplatePathPattern(pattern.Trim(), typeLower, slug, fields, fileIndex);
                if (!string.IsNullOrWhiteSpace(resolved))
                    return ValidateKnowledgeRelativePath(resolved.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? resolved : resolved + ".md");
            }
        }

        throw new ArgumentException($"path (or dir) is required when no Template path_pattern is declared for type '{typeName}'.");
    }

    private static string? ExpandTemplatePathPattern(
        string pattern,
        string sourceTypeKey,
        string slug,
        IReadOnlyDictionary<string, object?> fields,
        Graph<FileIndexNodeId, FileIndexNode, FileIndexEdge>? fileIndex)
    {
        var missing = false;
        var expanded = TemplateTokenRegex.Replace(pattern, match =>
        {
            var key = match.Groups["key"].Value;
            if (string.Equals(key, "slug", StringComparison.OrdinalIgnoreCase))
                return slug;

            if (string.Equals(key, "parent_dir", StringComparison.OrdinalIgnoreCase))
            {
                if (fields.TryGetValue("parent", out var pVal) && pVal is string pStr && !string.IsNullOrWhiteSpace(pStr)
                    && fileIndex is not null)
                {
                    var res = OkfBundleGraph.resolveConceptRef(
                        string.IsNullOrWhiteSpace(sourceTypeKey) ? FSharpOption<string>.None : FSharpOption<string>.Some(sourceTypeKey),
                        pStr.Trim(),
                        fileIndex);
                    if (res is ConceptRefResolution.Resolved resolved)
                    {
                        return Path.GetDirectoryName(resolved.Item.Id.ToRelativeFilePath())?.Replace('\\', '/') ?? "";
                    }
                    if (res is ConceptRefResolution.Ambiguous ambiguous)
                    {
                        var paths = string.Join(", ", ambiguous.Item.Select(m => m.Id.ToRelativeFilePath()).Take(5));
                        throw new ArgumentException($"Ambiguous parent identifier '{pStr}' matched multiple nodes: {paths}. Specify parent path.");
                    }
                }
                missing = true;
                return "";
            }

            if (fields.TryGetValue(key, out var val) && val is not null)
                return val.ToString()!.Trim();

            missing = true;
            return "";
        });

        return missing ? null : expanded.TrimStart('/');
    }

    private static string NormalizeKnowledgePathInput(string raw)
    {
        var p = raw.Trim().Replace('\\', '/').TrimStart('/');
        if (p.StartsWith("knowledge/", StringComparison.OrdinalIgnoreCase))
            p = p["knowledge/".Length..];
        return ValidateKnowledgeRelativePath(p);
    }

    private static Frontmatter ApplySetMap(Frontmatter fm, IReadOnlyDictionary<string, object?> map)
    {
        foreach (var (rawKey, val) in map)
        {
            var key = rawKey.Trim();
            switch (key.ToLowerInvariant())
            {
                case "type":
                    fm = fm with { Type = val?.ToString()?.Trim() };
                    break;
                case "title":
                    fm = fm with { Title = val?.ToString()?.Trim() };
                    break;
                case "description":
                    fm = fm with { Description = val?.ToString()?.Trim() };
                    break;
                case "status":
                    fm = fm with { Status = val?.ToString()?.Trim() };
                    break;
                case "superseded_by":
                    fm = fm with { SupersededBy = val?.ToString()?.Trim() };
                    break;
                case "stale_after":
                    fm = fm with { StaleAfter = val?.ToString()?.Trim() };
                    break;
                case "tags":
                    fm = fm with { Tags = AsStringList(val).ToArray() };
                    break;
                default:
                    fm = fm.WithExtensionValue(key, val);
                    break;
            }
        }

        return fm;
    }

    private static Frontmatter ApplyAddMap(Frontmatter fm, IReadOnlyDictionary<string, object?> map)
    {
        foreach (var (rawKey, val) in map)
        {
            var key = rawKey.Trim();
            if (string.Equals(key, "tags", StringComparison.OrdinalIgnoreCase))
            {
                var current = fm.Tags is null ? new List<string>() : new List<string>(fm.Tags);
                foreach (var item in AsStringList(val))
                {
                    if (!current.Contains(item, StringComparer.OrdinalIgnoreCase))
                        current.Add(item);
                }
                fm = fm with { Tags = current.ToArray() };
                continue;
            }

            if (val is IReadOnlyDictionary<string, object?> dictDelta)
            {
                var nextDict = ToStringKeyDictionary(fm.GetExtensionValue(key));
                foreach (var kv in dictDelta)
                    nextDict[kv.Key] = kv.Value;
                fm = fm.WithExtensionValue(key, nextDict);
                continue;
            }

            var currentList = AsStringList(fm.GetExtensionValue(key));
            foreach (var item in AsStringList(val))
            {
                if (!currentList.Contains(item, StringComparer.Ordinal))
                    currentList.Add(item);
            }
            fm = fm.WithExtensionValue(key, currentList);
        }

        return fm;
    }

    private static Frontmatter ApplyRemoveMap(Frontmatter fm, IReadOnlyDictionary<string, object?> map)
    {
        foreach (var (rawKey, val) in map)
        {
            var key = rawKey.Trim();
            if (string.Equals(key, "tags", StringComparison.OrdinalIgnoreCase))
            {
                if (fm.Tags is null)
                    continue;
                var toRemove = AsStringList(val).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = fm.Tags.Where(t => !toRemove.Contains(t)).ToArray();
                fm = fm with { Tags = next };
                continue;
            }

            if (val is null)
            {
                fm = fm.WithExtensionValue(key, null);
                continue;
            }

            var existingObj = fm.GetExtensionValue(key);
            if (existingObj is System.Collections.IDictionary)
            {
                var nextDict = ToStringKeyDictionary(existingObj);
                foreach (var k in AsStringList(val))
                    nextDict.Remove(k);
                fm = fm.WithExtensionValue(key, nextDict.Count == 0 ? null : nextDict);
                continue;
            }

            var currentList = AsStringList(existingObj);
            var removeSet = AsStringList(val).ToHashSet(StringComparer.Ordinal);
            currentList.RemoveAll(item => removeSet.Contains(item));
            fm = fm.WithExtensionValue(key, currentList);
        }

        return fm;
    }

    private static string RemoveSectionBlock(string text, string sectionId)
    {
        var startMarker = $"<!-- section:{sectionId} -->";
        var endMarker = $"<!-- /section:{sectionId} -->";
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        var end = start >= 0 ? text.IndexOf(endMarker, start, StringComparison.Ordinal) : -1;
        if (start < 0 || end < 0)
            return text;
        var before = text[..start].TrimEnd('\r', '\n');
        var after = text[(end + endMarker.Length)..].TrimStart('\r', '\n');
        return JoinBlocks(before, after);
    }

    private static Dictionary<string, object?> ToStringKeyDictionary(object? raw)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (raw is System.Collections.IDictionary source)
        {
            foreach (System.Collections.DictionaryEntry entry in source)
            {
                var k = entry.Key?.ToString();
                if (!string.IsNullOrWhiteSpace(k))
                    dict[k] = entry.Value;
            }
        }
        return dict;
    }

    private static List<string> AsStringList(object? raw)
    {
        var list = new List<string>();
        if (raw is null)
            return list;
        if (raw is string s)
        {
            if (!string.IsNullOrWhiteSpace(s))
                list.Add(s.Trim());
            return list;
        }
        if (raw is System.Collections.IEnumerable seq)
        {
            foreach (var item in seq)
            {
                var text = item?.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                    list.Add(text.Trim());
            }
        }
        return list;
    }

    private static string? NormalizeNonEmpty(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private static string Slugify(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            sb.Append(ch switch
            {
                'а' => "a", 'б' => "b", 'в' => "v", 'г' => "g", 'д' => "d", 'е' => "e", 'ё' => "e",
                'ж' => "zh", 'з' => "z", 'и' => "i", 'й' => "y", 'к' => "k", 'л' => "l", 'м' => "m",
                'н' => "n", 'о' => "o", 'п' => "p", 'р' => "r", 'с' => "s", 'т' => "t", 'у' => "u",
                'ф' => "f", 'х' => "kh", 'ц' => "ts", 'ч' => "ch", 'ш' => "sh", 'щ' => "shch",
                'ъ' => "", 'ы' => "y", 'ь' => "", 'э' => "e", 'ю' => "yu", 'я' => "ya",
                _ => ch.ToString()
            });
        }
        var replaced = SlugUnsafeRegex.Replace(sb.ToString(), "-");
        var collapsed = MultiDashRegex.Replace(replaced, "-").Trim('-');
        return string.IsNullOrEmpty(collapsed) ? "concept" : collapsed;
    }
}
