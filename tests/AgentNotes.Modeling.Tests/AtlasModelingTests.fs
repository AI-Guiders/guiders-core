module AgentNotes.Modeling.Tests.AtlasModelingTests

open System
open AIGuiders.Platform.Modeling.Graphs
open AgentNotes.Modeling
open OpenKnowledgeFormat
open Xunit

[<Fact>]
let ``AtlasProfile parses contour, layer, epistemic mapping, sections, and transfer algebraically`` () =
    let markdown =
        """---
type: KB
title: "Graph Substrate"
contour: u-ai
layer: l1
scope: door-to-singularity
world: software
subworld: dotnet-csharp
sections: [overview, rules]
epistemic:
  basis: inference
  confidence: high
  evidence_type: benchmark
transfer:
  default: allow-with-check
  boundary: software-to-kb
---

<!-- section:overview -->
Text
<!-- /section:overview -->
<!-- section:rules -->
More
<!-- /section:rules -->
"""

    let doc = ConceptFormatReader.Default.Read(markdown, ConceptId.Parse("worlds/software-dotnet-csharp/kb-graph"))
    let profile = AtlasProfile.FromDocument doc

    Assert.Equal(Some Contour.PersonalAi, profile.Contour)
    Assert.Equal(Some MemoryLayer.L1, profile.Layer)
    Assert.Equal(Some(ScopeId "door-to-singularity"), profile.Scope)
    Assert.Equal("software.dotnet-csharp", profile.World.Value.DottedId)
    Assert.Equal(EpistemicBasis.Inference, profile.Epistemic.Value.Basis)
    Assert.Equal(Some ConfidenceLevel.High, profile.Epistemic.Value.Confidence)
    Assert.Equal(TransferDefault.AllowWithCheck, profile.Transfer.Value.Default)
    Assert.Equal<SectionId list>([ SectionId "overview"; SectionId "rules" ], profile.Sections)

    let sectionFindings = AtlasValidation.validateSectionRegistry "worlds/software-dotnet-csharp/kb-graph.md" profile markdown
    Assert.Empty sectionFindings

[<Fact>]
let ``AtlasValidation detects section drift and personal-to-public contour mismatch`` () =
    let markdown =
        """---
type: Note
contour: o
sections: [declared-only]
---

<!-- section:body-only -->
Text
<!-- /section:body-only -->
"""

    let doc = ConceptFormatReader.Default.Read(markdown, ConceptId.Parse("personal/secret"))
    let profile = AtlasProfile.FromDocument doc

    let secFindings = AtlasValidation.validateSectionRegistry "personal/secret.md" profile markdown
    Assert.Contains(secFindings, fun f -> f.Code = "ATLAS001")
    Assert.Contains(secFindings, fun f -> f.Code = "ATLAS002")

    let contourFindings = AtlasValidation.validateContourLocation "personal/secret.md" profile
    Assert.Single contourFindings |> ignore
    Assert.Equal("ATLAS003", contourFindings.Head.Code)

[<Fact>]
let ``OkfBundleGraph builds graph, finds k-hop slice, shortest path, cycles, and contour leaks`` () =
    let bundle =
        BundleContent(
            "mem://atlas",
            [ BundleFile(
                  "index.md",
                  "---\nokf_version: \"0.3\"\ntitle: Atlas\n---\n")
              BundleFile(
                  "public/guide.md",
                  "---\ntype: KB\ntitle: Public Guide\ncontour: o\n---\n\nSee [secret](../personal/note.md).\n")
              BundleFile(
                  "personal/note.md",
                  "---\ntype: Note\ntitle: Secret\ncontour: u\n---\n\nSee [adr](../adr/001.md).\n")
              BundleFile(
                  "adr/001.md",
                  "---\ntype: ADR\ntitle: One\nsupersedes: adr/002\n---\n\n# 001\n")
              BundleFile(
                  "adr/002.md",
                  "---\ntype: ADR\ntitle: Two\nsupersedes: adr/001\n---\n\n# 002\n") ])

    let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle
    let validation = OkfBundleGraph.validate graph

    Assert.False validation.IsValid
    Assert.Contains(validation.Issues, fun i -> i.Code = "OKFG002")
    Assert.Contains(validation.Issues, fun i -> i.Code = "OKFG003")

    let path =
        OkfBundleGraph.shortestConceptPath
            (ConceptId.Parse "public/guide")
            (ConceptId.Parse "adr/001")
            graph
    Assert.True path.IsSome
    Assert.Equal(2, path.Value.Length)

    let slice = OkfBundleGraph.sliceNeighborhood 1 (ConceptId.Parse "personal/note") graph
    Assert.True(Graph.containsNode (BundleNodeId.Concept "public/guide") slice)
    Assert.True(Graph.containsNode (BundleNodeId.Concept "adr/001") slice)

    let mermaid = OkfBundleGraph.toMermaid slice
    Assert.Contains("flowchart LR", mermaid, StringComparison.Ordinal)
    Assert.Contains("MarkdownLink", mermaid, StringComparison.Ordinal)

[<Fact>]
let ``Idea implementations resolve as OKF §6 Uri references and queryConcepts filters typed nodes`` () =
    let bundle =
        BundleContent(
            "mem://atlas",
            [ BundleFile(
                  "index.md",
                  "---\nokf_version: \"0.3\"\ntitle: Atlas\n---\n")
              BundleFile(
                  "templates/meta/template-adr.md",
                  "---\ntype: Template\ntitle: ADR v2\ncontour: o\nstatus: stable\n---\n")
              BundleFile(
                  "ideas/architecture/dod-unnumbered-decisions.md",
                  """---
type: Idea
title: DOD without counters
description: Address decisions by domain/object/decision instead of counters.
status: stable
contour: o
layer: on-demand
scope: door-to-singularity
idea:
  domain: architecture
implementations:
  - target: guiders
    path: /templates/meta/template-adr.md
  - target: mathics3
    path: https://github.com/Mathics3/Mathics3-scanner/pull/186
---

# DOD
""") ])

    let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle
    let validation = OkfBundleGraph.validate graph
    Assert.True validation.IsValid

    let ideas =
        OkfBundleGraph.projectConcepts
            [ GraphFacet.Kind ConceptKind.Idea
              GraphFacet.Domain "architecture"
              GraphFacet.Contour Contour.Public
              GraphFacet.Layer MemoryLayer.OnDemand
              GraphFacet.Scope(ScopeId "door-to-singularity")
              GraphFacet.Status LifecycleStatus.Stable ]
            (Some(BundleNodeId.Concept "templates/meta/template-adr"))
            (Some BundleEdgeKind.Implementation)
            (Some "ideas")
            (Some "counters")
            graph

    let idea = Assert.Single ideas
    Assert.Equal("ideas/architecture/dod-unnumbered-decisions", idea.Id.Value)
    Assert.Equal(Some "architecture", idea.Atlas.Domain)
    Assert.Equal(2, idea.Atlas.Implementations.Length)

    let outgoing, _ = OkfBundleGraph.conceptConnections idea.Id graph
    Assert.Contains(
        outgoing,
        fun b ->
            b.Edge.Kind = BundleEdgeKind.Implementation
            && b.To = BundleNodeId.Concept "templates/meta/template-adr")
    Assert.Contains(
        outgoing,
        fun b ->
            b.Edge.Kind = BundleEdgeKind.Implementation
            && b.To = BundleNodeId.External "https://github.com/Mathics3/Mathics3-scanner/pull/186")

[<Fact>]
let ``OkfBundleGraph extracts generic Extension links, parent hierarchy edges, cycles, and arbitrary Field facets`` () =
    let bundle =
        BundleContent(
            "mem://atlas",
            [ BundleFile(
                  "index.md",
                  "---\nokf_version: \"0.3\"\ntitle: Atlas\n---\n")
              BundleFile(
                  "work/projects/org/root-proj/README.md",
                  "---\ntype: Project\ntitle: Root Project\nstatus: stable\nstate: active\nproject: root-proj\nscope: org\nlinks:\n  child: work/projects/org/root-proj/child-proj/README.md\n---\n")
              BundleFile(
                  "work/projects/org/root-proj/child-proj/README.md",
                  "---\ntype: Project\ntitle: Child Project\nstatus: stable\nstate: active\nproject: child-proj\nparent: root-proj\nscope: org\n---\n") ])

    let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle
    let validation = OkfBundleGraph.validate graph
    Assert.True validation.IsValid

    let rootOut, rootIn = OkfBundleGraph.conceptConnections (ConceptId.Parse "work/projects/org/root-proj/README") graph
    Assert.Contains(rootOut, fun b -> b.Edge.FieldName = Some "links.child" && b.To = BundleNodeId.Concept "work/projects/org/root-proj/child-proj/README")
    Assert.Contains(rootIn, fun b -> b.Edge.Kind = BundleEdgeKind.Parent && b.From = BundleNodeId.Concept "work/projects/org/root-proj/child-proj/README")

    let activeChildren =
        OkfBundleGraph.projectConcepts
            [ GraphFacet.Field("state", "active")
              GraphFacet.Field("parent", "root-proj") ]
            None
            None
            None
            None
            graph
    let child = Assert.Single activeChildren
    Assert.Equal("work/projects/org/root-proj/child-proj/README", child.Id.Value)

    let cyclicBundle =
        BundleContent(
            "mem://cycle",
            [ BundleFile("index.md", "---\nokf_version: \"0.3\"\ntitle: Atlas\n---\n")
              BundleFile("a.md", "---\ntype: CustomNode\ntitle: A\ncustomnode: a\nparent: b\n---\n")
              BundleFile("b.md", "---\ntype: CustomNode\ntitle: B\ncustomnode: b\nparent: a\n---\n") ])
    let cyclicValidation = OkfBundleGraph.build ConceptFormatReader.Default cyclicBundle |> OkfBundleGraph.validate
    Assert.False cyclicValidation.IsValid
    Assert.Contains(cyclicValidation.Issues, fun i -> i.Code = "OKFG002")
