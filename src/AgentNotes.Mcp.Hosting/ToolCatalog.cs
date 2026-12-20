using System.Text.Json;
using Tool = ModelContextProtocol.Protocol.Tool;

/// <summary>Universal Open Knowledge Format (OKF v0.3) MCP tool catalog.</summary>
public static class ToolCatalog
{
    private static JsonElement Schema(object schema) => JsonSerializer.SerializeToElement(schema);

    private static object ValidationSchema() => new
    {
        type = "object",
        additionalProperties = true,
        properties = new
        {
            ok = new { type = "boolean" },
            okf_version = new { type = "string" },
            conformant = new { type = "boolean" },
            graph_valid = new { type = "boolean" },
            okf_errors = new { type = "integer" },
            okf_warnings = new { type = "integer" },
            graph_issue_count = new { type = "integer" },
            atlas_issue_count = new { type = "integer" },
            graph_issues = new { type = "array", items = new { type = "object", additionalProperties = true } },
            atlas_issues = new { type = "array", items = new { type = "object", additionalProperties = true } },
            errors = new { type = "array", items = new { type = "object", additionalProperties = true } }
        },
        required = new[] { "ok", "conformant", "graph_valid" }
    };

    public static List<Tool> Build() =>
    [
        new()
        {
            Name = "okf_list",
            Description = "Query and validate concepts and relations in any OKF v0.3 bundle (directory with profile.json or OKF index.md). Supports boolean and relational filtering via where (and/or/not, eq/neq/in/not_in/contains/exists over any YAML frontmatter field, tag, and directed or undirected graph edges connected_to/outgoing_to/incoming_from/edge_kind/has_outgoing/has_incoming), substring query, custom fields projection, and bundle + profile.json graph validation.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    bundle = new { type = "string", description = "Path to an OKF bundle directory (with profile.json or index.md) or repository root. Optional when a default primary root is configured." },
                    root_id = new { type = "string", description = "Configured bundle root identifier from server config (optional)." },
                    subdir = new { type = "string", description = "Subdirectory filter inside the bundle (empty = entire bundle, '.' = root-level hub concepts only)." },
                    type = new { type = "string", description = "OKF concept type filter (e.g. Claim, Operator, Entity, Publication, Metric, ADR, Project, Template)." },
                    status = new { type = "string", description = "OKF lifecycle status filter: draft | stable | deprecated." },
                    trust = new { type = "string", description = "OKF trust tier filter: unverified | machine-confirmed | human-reviewed." },
                    where = new { type = "object", description = "Boolean and graph filter over any frontmatter field, tag, or relation: { field: value | { eq, neq, in, not_in, contains, exists }, and: [...], or: [...], not: {...}, tag, connected_to, outgoing_to, incoming_from, edge_kind, has_outgoing, has_incoming }." },
                    edge_kind = new { type = "string", description = "Filter concepts participating in edges of this kind (DependsOn, Supersedes, MarkdownLink, Parent, SourceResource, or any custom profile relation such as proves, solves, sort_m, sort_t, nodes, file)." },
                    connected_to = new { type = "string", description = "Filter concepts connected to this Concept ID, relative path, or external artifact/URI." },
                    query = new { type = "string", description = "Case-insensitive substring search across concept id, title, and description." },
                    include_fields = new { type = "boolean", description = "Include custom frontmatter extension fields on each returned concept (default false)." },
                    validate = new { type = "boolean", description = "Run OKF v0.3 + graph + profile.json validation (including sort_purity_guards) and attach validation report (default false)." },
                    include_warnings = new { type = "boolean", description = "Include warning-level findings when validate=true (default false)." },
                    limit = new { type = "integer", description = "Maximum concepts returned (1–500, default 200)." }
                },
                required = Array.Empty<string>()
            }),
            OutputSchema = Schema(new
            {
                type = "object",
                additionalProperties = true,
                properties = new
                {
                    ok = new { type = "boolean" },
                    path = new { type = "string" },
                    cache = new { type = "string" },
                    typed = new { type = "boolean" },
                    total = new { type = "integer" },
                    returned = new { type = "integer" },
                    hub = new { type = "boolean" },
                    files = new
                    {
                        type = "array",
                        items = new
                        {
                            type = "object",
                            additionalProperties = true,
                            properties = new
                            {
                                id = new { type = "string" },
                                path = new { type = "string" },
                                type = new { type = "string" },
                                title = new { type = "string" },
                                description = new { type = "string" },
                                status = new { type = "string" },
                                trust = new { type = "string" },
                                tags = new { type = "array", items = new { type = "string" } },
                                fields = new { type = "object", additionalProperties = true },
                                out_degree = new { type = "integer" },
                                in_degree = new { type = "integer" }
                            },
                            required = new[] { "path" }
                        }
                    },
                    validation = ValidationSchema()
                },
                required = new[] { "ok", "path", "total", "returned", "files" }
            })
        },
        new()
        {
            Name = "okf_get",
            Description = "Read a concept or traverse its graph neighborhood in an OKF v0.3 bundle by path, id, or unambiguous where filter. Modes: outline (default: full frontmatter fields + section outline + incoming/outgoing graph edges), full (Markdown content in JSON envelope), slice (k-hop subgraph), path (shortest path to target), mermaid (Mermaid neighborhood diagram), closure (topological prerequisite DAG closure), dependents (reverse topological dependent DAG closure).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Relative path inside the bundle (or unambiguous concept suffix)." },
                    id = new { type = "string", description = "Concept ID or unambiguous concept identifier." },
                    where = new { type = "object", description = "Boolean/field filter matching a single concept node." },
                    mode = new { type = "string", description = "outline (default) | full | slice | path | mermaid | closure | dependents." },
                    section = new { type = "string", description = "Extract a single section by heading slug/title or <!-- section:id --> marker." },
                    target = new { type = "string", description = "Target path or Concept ID for mode=path." },
                    hops = new { type = "integer", description = "Neighborhood radius for mode=slice|mermaid (1–4, default 1)." },
                    preview_lines = new { type = "integer", description = "Preview lines per section in mode=outline (1–40, default 5)." },
                    offset = new { type = "integer", description = "1-based start line for mode=full." },
                    limit = new { type = "integer", description = "Max lines (mode=full) or max nodes/edges (mode=slice|closure|dependents, 1–500)." },
                    bundle = new { type = "string", description = "Path to an OKF bundle directory or repository root (optional)." },
                    root_id = new { type = "string", description = "Configured bundle root identifier (optional)." }
                },
                required = Array.Empty<string>()
            }),
            OutputSchema = Schema(new
            {
                type = "object",
                additionalProperties = true,
                properties = new
                {
                    ok = new { type = "boolean" },
                    mode = new { type = "string" },
                    path = new { type = "string" },
                    file_path = new { type = "string" },
                    id = new { type = "string" },
                    frontmatter = new { type = "object", additionalProperties = true },
                    frontmatter_error = new { type = "string" },
                    section_ids = new { type = "array", items = new { type = "string" } },
                    preferred = new { type = "object", additionalProperties = true },
                    sections = new { type = "array", items = new { type = "object", additionalProperties = true } },
                    has_section_markers = new { type = "boolean" },
                    graph = new { type = "object", additionalProperties = true },
                    section = new { type = "string" },
                    offset = new { type = "integer" },
                    limit = new { type = "integer" },
                    content = new { type = "string" },
                    cache = new { type = "string" },
                    knowledge_root = new { type = "string" },
                    seed = new { type = "string" },
                    hops = new { type = "integer" },
                    total_nodes = new { type = "integer" },
                    total_edges = new { type = "integer" },
                    returned = new { type = "integer" },
                    nodes = new { type = "array", items = new { type = "object", additionalProperties = true } },
                    edges = new { type = "array", items = new { type = "object", additionalProperties = true } },
                    from = new { type = "string" },
                    to = new { type = "string" },
                    found = new { type = "boolean" },
                    length = new { type = "integer" },
                    steps = new { type = "array", items = new { type = "object", additionalProperties = true } },
                    mermaid = new { type = "string" },
                    error = new { type = "string" }
                },
                required = new[] { "ok", "mode" }
            })
        },
        new()
        {
            Name = "okf_add",
            Description = "Create a new OKF v0.3 concept in a bundle with type, title, arbitrary YAML frontmatter fields, and optional Markdown body. Path is resolved from explicit path, dir (+ slug), or a matching Template path_pattern, serialized via OKF AST and validated against bundle + profile.json rules.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    type = new { type = "string", description = "OKF concept type (e.g. Claim, Operator, Entity, Publication, Metric, ADR, Project, Note)." },
                    title = new { type = "string", description = "Concept title." },
                    description = new { type = "string", description = "Short summary description." },
                    status = new { type = "string", description = "OKF lifecycle status: draft (default) | stable | deprecated." },
                    tags = new { type = "array", items = new { type = "string" }, description = "OKF tags." },
                    fields = new { type = "object", description = "Custom profile frontmatter fields (e.g. sort, domain, depends_on, proves, solves, sort_m, sort_t, nodes, file, x-owner, ...)." },
                    body = new { type = "string", description = "Optional Markdown body below YAML frontmatter." },
                    path = new { type = "string", description = "Explicit relative .md path inside the bundle (e.g. operators/dirac.md or claims/01-axiom.md)." },
                    dir = new { type = "string", description = "Target directory inside the bundle when path is omitted." },
                    slug = new { type = "string", description = "Optional filename slug when path is omitted." },
                    bundle = new { type = "string", description = "Path to an OKF bundle directory or repository root (optional)." },
                    root_id = new { type = "string", description = "Configured bundle root identifier (optional)." }
                },
                required = new[] { "type", "title" }
            }),
            OutputSchema = Schema(new
            {
                type = "object",
                additionalProperties = true,
                properties = new
                {
                    ok = new { type = "boolean" },
                    operation = new { type = "string" },
                    path = new { type = "string" },
                    id = new { type = "string" },
                    type = new { type = "string" },
                    validation = ValidationSchema()
                },
                required = new[] { "ok", "operation", "path", "id", "type", "validation" }
            })
        },
        new()
        {
            Name = "okf_update",
            Description = "Patch an existing OKF v0.3 concept selected by path, id, or where: mutate frontmatter fields (set, add, remove), replace/append Markdown body or update/delete a section block, or relocate via move_to with lossless OKF AST round-trip and post-write graph validation. Relocation also rewrites stale references across the bundle (body links pointing to the moved path and bundle-root-relative frontmatter refs in other concepts, plus the moved card's own body links) and reports them in rewritten_references. Sections can also be addressed by Markdown heading (heading param resolved via the Markdig AST: atomic replace of direct content, whole-branch delete, or insert_after_heading).",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Relative path inside the bundle." },
                    id = new { type = "string", description = "Concept ID or unambiguous concept identifier." },
                    where = new { type = "object", description = "Boolean/field filter matching a single concept node." },
                    set = new { type = "object", description = "Set or replace frontmatter core or extension fields." },
                    add = new { type = "object", description = "Append items to list fields or merge entries into map fields." },
                    remove = new { type = "object", description = "Remove items from list fields or keys from map fields (null removes the field)." },
                    body = new { type = "string", description = "Replace Markdown body below frontmatter while preserving frontmatter." },
                    append_body = new { type = "string", description = "Append Markdown text to the end of the concept body." },
                    section_id = new { type = "string", description = "Section marker ID <!-- section:ID --> to update or delete." },
                    section_content = new { type = "string", description = "New section content (when delete_section=false)." },
                    delete_section = new { type = "boolean", description = "Delete section_id block (default false)." },
                    move_to = new { type = "string", description = "New relative path inside the bundle to move/rename the concept." },
                    heading = new { type = "string", description = "Markdown heading slug or title for atomic section update/delete, resolved through the Markdig AST (same keys as the okf_get section read param; writes require an unambiguous match and report candidate slugs on collision). With section_content: replaces the direct content under the heading and keeps nested subsections. With delete_section: removes the whole branch (heading, content, nested subsections)." },
                    insert_after_heading = new { type = "string", description = "Markdown heading slug or title after whose whole branch a new section is inserted; empty string appends at the end of the body. Requires section_content containing the new section's own heading line." },
                    bundle = new { type = "string", description = "Path to an OKF bundle directory or repository root (optional)." },
                    root_id = new { type = "string", description = "Configured bundle root identifier (optional)." }
                },
                required = Array.Empty<string>()
            }),
            OutputSchema = Schema(new
            {
                type = "object",
                additionalProperties = true,
                properties = new
                {
                    ok = new { type = "boolean" },
                    operation = new { type = "string" },
                    path = new { type = "string" },
                    previous_path = new { type = "string" },
                    id = new { type = "string" },
                    validation = ValidationSchema()
                },
                required = new[] { "ok", "operation", "path", "id", "validation" }
            })
        },
        new()
        {
            Name = "okf_delete",
            Description = "Delete an OKF v0.3 concept selected by path, id, or where. By default (force=false), refuses deletion when incoming graph edges from other concepts reference the target node.",
            InputSchema = Schema(new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Relative path inside the bundle." },
                    id = new { type = "string", description = "Concept ID or unambiguous concept identifier." },
                    where = new { type = "object", description = "Boolean/field filter matching a single concept node." },
                    force = new { type = "boolean", description = "Delete even if incoming graph edges reference this concept (default false)." },
                    bundle = new { type = "string", description = "Path to an OKF bundle directory or repository root (optional)." },
                    root_id = new { type = "string", description = "Configured bundle root identifier (optional)." }
                },
                required = Array.Empty<string>()
            }),
            OutputSchema = Schema(new
            {
                type = "object",
                additionalProperties = true,
                properties = new
                {
                    ok = new { type = "boolean" },
                    operation = new { type = "string" },
                    path = new { type = "string" },
                    id = new { type = "string" },
                    status = new { type = "string" }
                },
                required = new[] { "ok", "operation", "path" }
            })
        }
    ];

    public static IReadOnlyList<(string Name, string Description)> ListSummaries() =>
        Build()
            .Select(t => (t.Name, t.Description ?? ""))
            .ToArray();
}
