# AIGuiders.AgentNotes.Modeling

Typed Atlas profile extensions, validation rules, and link-graph queries for Open Knowledge Format bundles.

## What you get

- Typed F# models for Atlas frontmatter extensions:

```yaml
contour: g
layer: l1
scope: door-to-singularity
world: software
subworld: dotnet-csharp
sections: [overview, rules]
```

- Consistency checks for declared sections vs body markers and private-to-public contour isolation.
- Immutable bundle graph to detect dependency cycles, slice k-hop neighborhoods, find shortest paths, and render Mermaid diagrams.

## Quick start

```fsharp
open OpenKnowledgeFormat
open AgentNotes.Modeling

let bundle = BundleContent.LoadFromDirectory("path/to/knowledge")
let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle
let validation = OkfBundleGraph.validate graph

let slice = OkfBundleGraph.sliceNeighborhood 1 (ConceptId.Parse "worlds/my-note") graph
let mermaid = OkfBundleGraph.toMermaid slice
```

## Problem

- Reading Atlas metadata as loose strings leaves typos and invalid contour or layer values undetected until runtime.
- Per-file checks miss cross-file issues such as cyclic `supersedes` / `depends_on` chains or public concepts linking to private notes.
- Navigating related knowledge around a concept is hard without graph neighborhood queries.

## Solution

- Maps YAML extension keys into strict discriminated unions and records on top of `OpenKnowledgeFormat`.
- Builds an immutable directed graph over the bundle for cycle checks, contour isolation, k-hop slicing, and Mermaid export.

## When not to use

- You only need standard [OKF v0.3](https://github.com/open-knowledge-format/open-knowledge-format/blob/main/SPEC.md) parsing or validation without Atlas extensions — use `OpenKnowledgeFormat`.
- You need disk storage, TOML configuration, search indexing, or MCP tools — use `AIGuiders.AgentNotes.Core`.

## Learn more

- [AI-Guiders/guiders-core](https://github.com/AI-Guiders/guiders-core)

---

MIT · [Source & issues](https://github.com/AI-Guiders/guiders-core) · part of the Guiders federation
