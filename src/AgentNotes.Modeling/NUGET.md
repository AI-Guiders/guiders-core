# AIGuiders.AgentNotes.Modeling

Pure functional F# domain model for the Atlas OKF extension profile, contour and section-registry validation, and indexed bundle graph over OpenKnowledgeFormat and AIGuiders.Platform.Modeling.Graphs.

## What you get

- Algebraic Atlas profile (`AtlasProfile` + `AtlasProfileDto`):
  - `Contour` (`Personal` | `PersonalHuman` | `PersonalAi` | `Group` | `Public` | `Custom`) with wire serialization and public-export guards
  - `MemoryLayer` (`HotStub` | `L1` | `OnDemand` | `Custom`), `ScopeId`, `SectionId`, and `WorldRef` (`world.subworld`)
  - `EpistemicClaim` (`EpistemicBasis`, `ConfidenceLevel`, evidence type, falsification trigger) and `TransferPolicy` (`TransferDefault`)
- Pure validation rules (`AtlasValidation`):
  - `extractBodySectionMarkers` and `validateSectionRegistry` (`ATLAS001` / `ATLAS002`) for drift between frontmatter `sections:` and `<!-- section:ID -->` markers
  - `validateContourLocation` (`ATLAS003`) to prevent `contour: o` declarations inside `personal/`
- Indexed bundle graph (`OkfBundleGraph` over `AIGuiders.Platform.Modeling.Graphs`):
  - `BundleNodeId`, `BundleNode`, `BundleEdgeKind`, `BundleEdge`
  - `build` from in-memory `BundleContent` and `IConceptFormatReader` (zero filesystem IO)
  - `validate` checking closed endpoints (`OKFG001`), lifecycle/dependency cycles (`OKFG002`), and public-to-personal contour leaks (`OKFG003`)
  - `sliceNeighborhood`, `shortestConceptPath`, and `toMermaid`

## Quick start

```fsharp
open OpenKnowledgeFormat
open AgentNotes.Modeling

let bundle = BundleContent.LoadFromDirectory("path/to/knowledge")
let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle
let report = OkfBundleGraph.validate graph

let slice = OkfBundleGraph.sliceNeighborhood 1 (ConceptId.Parse "adr/028-okf-native-sources-sharpyaml-markdig") graph
let mermaid = OkfBundleGraph.toMermaid slice
```

## Problem

- Storing domain fields such as `contour`, `layer`, `epistemic`, and `transfer` as raw nullable strings pushes schema and boundary errors to runtime.
- Hand-written frontmatter splitters and regex-only section checks cannot enforce cross-concept invariants such as cycle-free `supersedes` / `depends_on` chains or contour isolation across bundle links.
- Coupling validation and graph traversal to direct filesystem reads prevents deterministic in-memory testing and pure context slicing.

## Solution

- Separates tolerant YAML binding (`AtlasProfileDto` registered via `UseProfile<AtlasProfileDto>()`) from strict immutable F# discriminated unions and records (`AtlasProfile`), proven in [`AIGuiders.AgentNotes.Core`](https://github.com/AI-Guiders/guiders-core/tree/develop/src/AgentNotes.Core) and [`AtlasModelingTests.fs`](https://github.com/AI-Guiders/guiders-core/blob/develop/tests/AgentNotes.Modeling.Tests/AtlasModelingTests.fs).
- Models the OKF bundle as a strongly typed `Graph<BundleNodeId, BundleNode, BundleEdge>` on top of [`AIGuiders.Platform.Modeling.Graphs`](https://github.com/AI-Guiders/guiders-fsharp/tree/develop/src/AIGuiders.Platform.Modeling.Graphs) and [`OpenKnowledgeFormat`](https://github.com/AI-Guiders/open-knowledge-format).
- Keeps all validation, path resolution, k-hop neighborhood slicing, and Mermaid projection pure over `BundleContent`.

## When not to use

- Vendor-neutral OKF parsing, round-trip rendering, or standard conformance checking without Atlas-specific conventions — use [`OpenKnowledgeFormat`](https://www.nuget.org/packages/OpenKnowledgeFormat) directly.
- File I/O, TOML configuration loading, tag index caching, or MCP tool dispatch — use `AIGuiders.AgentNotes.Core` (C# execution layer).

## Learn more

- [Guiders Core monorepo](https://github.com/AI-Guiders/guiders-core)
- [OpenKnowledgeFormat](https://github.com/AI-Guiders/open-knowledge-format)
- [AIGuiders.Platform.Modeling.Graphs](https://github.com/AI-Guiders/guiders-fsharp)

---

MIT · [Source & issues](https://github.com/AI-Guiders/guiders-core) · part of the Guiders federation
