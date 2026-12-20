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

[<Fact>]
let ``OkfBundleGraph projectConcepts ranks central project/title hits above archive description matches and supports prepared builds`` () =
    let bundle =
        BundleContent(
            "mem://ranking",
            [ BundleFile(
                  "index.md",
                  "---\nokf_version: \"0.3\"\ntitle: Ranking Atlas\n---\n")
              BundleFile(
                  "personal/ah-history/ah-hot-full-00.md",
                  "---\ntype: Note\ntitle: File Preamble\ndescription: \"**Source:** PersonalCursorFolder/.cascade-ide/agent-notes.md\"\nstatus: stable\ntags: [history]\n---\n")
              BundleFile(
                  "work/projects/cascade-ide/README.md",
                  "---\ntype: Project\ntitle: CascadeIDE (cascade-ide)\ndescription: Agent IDE workspace.\nstatus: stable\nproject: cascade-ide\ntags: [cascade-ide, ssot]\n---\n")
              BundleFile(
                  "work/projects/cascade-ide/spec.md",
                  "---\ntype: KB\ntitle: Cascade IDE Architecture\nstatus: stable\nproject: cascade-ide\n---\n\nPart of [project](README.md).\n")
              BundleFile(
                  "work/projects/cascade-ide/old-draft.md",
                  "---\ntype: Note\ntitle: CascadeIDE Legacy Draft\nstatus: deprecated\nproject: cascade-ide\n---\n") ])

    let directGraph = OkfBundleGraph.build ConceptFormatReader.Default bundle
    let prepared =
        bundle.Files
        |> Seq.choose (OkfBundleGraph.tryPrepareConcept ConceptFormatReader.Default)
        |> Seq.toArray
    let preparedGraph = OkfBundleGraph.buildFromPrepared bundle prepared

    Assert.Equal(directGraph.NodeCount, preparedGraph.NodeCount)
    Assert.Equal(directGraph.EdgeCount, preparedGraph.EdgeCount)

    let singleTokenHits =
        OkfBundleGraph.projectConcepts [] None None None (Some "cascade-ide") preparedGraph
    Assert.Equal(4, singleTokenHits.Length)
    Assert.Equal("work/projects/cascade-ide/README", singleTokenHits.[0].Id.Value)
    Assert.Equal("work/projects/cascade-ide/spec", singleTokenHits.[1].Id.Value)
    Assert.Equal("personal/ah-history/ah-hot-full-00", singleTokenHits.[2].Id.Value)
    Assert.Equal("work/projects/cascade-ide/old-draft", singleTokenHits.[3].Id.Value)

    let multiTokenHits =
        OkfBundleGraph.projectConcepts [] None None None (Some "cascade ide") preparedGraph
    Assert.True(multiTokenHits.Length >= 2)
    Assert.Equal("work/projects/cascade-ide/spec", multiTokenHits.[0].Id.Value)
    Assert.Equal("work/projects/cascade-ide/README", multiTokenHits.[1].Id.Value)

    // None textQuery preserves alphabetical (Status, Id.Value) ordering.
    let unfiltered = OkfBundleGraph.projectConcepts [] None None None None preparedGraph
    Assert.Equal("personal/ah-history/ah-hot-full-00", unfiltered.[0].Id.Value)

[<Fact>]
let ``OkfBundleGraph filterConcepts evaluates boolean AND OR NOT over arbitrary YAML fields and edges and ranks archived below active`` () =
    let bundle =
        BundleContent(
            "mem://bool",
            [ BundleFile("index.md", "---\nokf_version: \"0.3\"\ntitle: Bool Atlas\n---\n")
              BundleFile(
                  "projects/active-proj/README.md",
                  "---\ntype: Project\ntitle: Atlas Active\nstatus: stable\nstate: active\nproject: active-proj\ntags: [core]\n---\n")
              BundleFile(
                  "projects/archived-proj/README.md",
                  "---\ntype: Project\ntitle: Atlas Archived\nstatus: stable\nstate: archived\nproject: archived-proj\n---\n")
              BundleFile(
                  "adr/001.md",
                  "---\ntype: ADR\ntitle: Graph Query ADR\nstatus: stable\nparent: projects/active-proj/README.md\n---\n")
              BundleFile(
                  "notes/legacy.md",
                  "---\ntype: Note\ntitle: Old Note\nstatus: deprecated\n---\n") ])

    let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle

    // (type = Project && state = archived) || (type = ADR && status != deprecated)
    let expr =
        ConceptFilter.orAny
            [ ConceptFilter.andAll [ ConceptFilter.eq "type" "Project"; ConceptFilter.eq "state" "archived" ]
              ConceptFilter.andAll [ ConceptFilter.eq "type" "ADR"; ConceptFilter.neq "status" "deprecated" ] ]

    let hits = OkfBundleGraph.filterConcepts expr None graph
    Assert.Equal<string list>(
        [ "adr/001"; "projects/archived-proj/README" ],
        hits |> List.map (fun c -> c.Id.Value))

    // state != archived includes concepts with active state OR without state field, excludes archived
    let notArchived =
        OkfBundleGraph.filterConcepts (ConceptFilter.neq "state" "archived") None graph
    Assert.DoesNotContain(notArchived, fun c -> c.Id.Value = "projects/archived-proj/README")
    Assert.Contains(notArchived, fun c -> c.Id.Value = "projects/active-proj/README")
    Assert.Contains(notArchived, fun c -> c.Id.Value = "adr/001")

    // state exists && state != archived -> only active-proj
    let activeOnly =
        OkfBundleGraph.filterConcepts
            (ConceptFilter.andAll [ ConceptFilter.exists "state"; ConceptFilter.neq "state" "archived" ])
            None
            graph
    let singleActive = Assert.Single activeOnly
    Assert.Equal("projects/active-proj/README", singleActive.Id.Value)

    // OR with edge + tag
    let edgeOrTag =
        OkfBundleGraph.filterConcepts
            (ConceptFilter.orAny
                [ ConceptFilter.Tag "core"
                  ConceptFilter.ConnectedTo(BundleNodeId.Concept "projects/active-proj/README", Some BundleEdgeKind.Parent) ])
            None
            graph
    Assert.Equal<string list>(
        [ "adr/001"; "projects/active-proj/README" ],
        edgeOrTag |> List.map (fun c -> c.Id.Value))

    // Query ranking invariant: active ranks above state: archived even when both match title
    let ranked =
        OkfBundleGraph.filterConcepts (ConceptFilter.eq "type" "Project") (Some "Atlas") graph
    Assert.Equal<string list>(
        [ "projects/active-proj/README"; "projects/archived-proj/README" ],
        ranked |> List.map (fun c -> c.Id.Value))

[<Fact>]
let ``BundleFileIndex recursive tree resolves suffix paths, aliases, collisions as Ambiguous, and root escapes as External`` () =
    let bundle =
        BundleContent(
            "mem://tree-index",
            [ BundleFile("index.md", "---\nokf_version: \"0.3\"\ntitle: Root\n---\n")
              BundleFile(
                  "work/projects/alpha/notes/README.md",
                  "---\ntype: Project\ntitle: Alpha Notes\nproject: alpha-notes\naliases: [alpha-hub]\n---\n")
              BundleFile(
                  "work/projects/beta/notes/README.md",
                  "---\ntype: Project\ntitle: Beta Notes\nproject: beta-notes\n---\n")
              BundleFile(
                  "work/projects/alpha/spec.md",
                  "---\ntype: KB\ntitle: Alpha Spec\n---\n\nSee [escape](../../../../outside.md) and [root](../../../index.md).\n")
              BundleFile(
                  "work/projects/beta/spec.md",
                  "---\ntype: KB\ntitle: Beta Spec\n---\n")
              BundleFile(
                  "work/shared/x/item.md",
                  "---\ntype: Note\ntitle: X Item\n---\n")
              BundleFile(
                  "work/shared/y/item.md",
                  "---\ntype: Note\ntitle: Y Item\n---\n")
              BundleFile(
                  "a/sub/leaf.md",
                  "---\ntype: Note\ntitle: Leaf A\n---\n")
              BundleFile(
                  "b/sub/leaf.md",
                  "---\ntype: Note\ntitle: Leaf B\n---\n")
              BundleFile(
                  "src/Runner.fs",
                  "// source resource") ])

    let prepared =
        bundle.Files
        |> Seq.choose (OkfBundleGraph.tryPrepareConcept ConceptFormatReader.Default)
        |> Seq.toArray
    let built = OkfBundleGraph.buildFromPreparedWithIndex bundle prepared
    let index = built.FileIndex

    // Recursive tree structure edges exist
    Assert.True(Graph.containsNode (FileIndexNodeId.Dir "work/projects/alpha/notes") index)
    Assert.True(Graph.containsNode (FileIndexNodeId.File "src/runner.fs") index)

    // Colliding bare directory READMEs and filenames return Ambiguous instead of silent first-match
    match OkfBundleGraph.resolveConceptRef None "notes" index with
    | ConceptRefResolution.Ambiguous items ->
        Assert.Equal<string list>(
            [ "work/projects/alpha/notes/README"; "work/projects/beta/notes/README" ],
            items |> List.map (fun c -> c.Id.Value))
    | other -> Assert.Fail($"Expected Ambiguous for 'notes', got {other}")

    match OkfBundleGraph.resolveConceptRef None "README" index with
    | ConceptRefResolution.Ambiguous items -> Assert.Equal(2, items.Length)
    | other -> Assert.Fail($"Expected Ambiguous for 'README', got {other}")

    match OkfBundleGraph.resolveConceptRef None "spec" index with
    | ConceptRefResolution.Ambiguous items -> Assert.Equal(2, items.Length)
    | other -> Assert.Fail($"Expected Ambiguous for 'spec', got {other}")

    // Partial suffix paths disambiguate via recursive tree walk
    match OkfBundleGraph.resolveConceptRef None "alpha/notes" index with
    | ConceptRefResolution.Resolved c -> Assert.Equal("work/projects/alpha/notes/README", c.Id.Value)
    | other -> Assert.Fail($"Expected Resolved for 'alpha/notes', got {other}")

    match OkfBundleGraph.resolveConceptRef None "beta/spec" index with
    | ConceptRefResolution.Resolved c -> Assert.Equal("work/projects/beta/spec", c.Id.Value)
    | other -> Assert.Fail($"Expected Resolved for 'beta/spec', got {other}")

    // Ambiguous suffix stays Ambiguous
    match OkfBundleGraph.resolveConceptRef None "x/item" index with
    | ConceptRefResolution.Resolved c -> Assert.Equal("work/shared/x/item", c.Id.Value)
    | other -> Assert.Fail($"Expected Resolved for 'x/item', got {other}")

    match OkfBundleGraph.resolveConceptRef None "shared/x/item" index with
    | ConceptRefResolution.Resolved c -> Assert.Equal("work/shared/x/item", c.Id.Value)
    | other -> Assert.Fail($"Expected Resolved for 'shared/x/item', got {other}")

    match OkfBundleGraph.resolveConceptRef None "sub/leaf" index with
    | ConceptRefResolution.Ambiguous items ->
        Assert.Equal<string list>([ "a/sub/leaf"; "b/sub/leaf" ], items |> List.map (fun c -> c.Id.Value))
    | other -> Assert.Fail($"Expected Ambiguous for 'sub/leaf', got {other}")

    // Alias resolves uniquely
    match OkfBundleGraph.resolveConceptRef None "alpha-hub" index with
    | ConceptRefResolution.Resolved c -> Assert.Equal("work/projects/alpha/notes/README", c.Id.Value)
    | other -> Assert.Fail($"Expected Resolved for alias 'alpha-hub', got {other}")

    // OKF §6 escape above bundle root becomes External; index.md stays Reserved
    let specOut, _ = OkfBundleGraph.conceptConnections (ConceptId.Parse "work/projects/alpha/spec") built.Graph
    Assert.Contains(specOut, fun b -> b.To = BundleNodeId.External "../../../../outside.md")
    Assert.Contains(specOut, fun b -> b.To = BundleNodeId.Reserved "index.md")

[<Fact>]
let ``OkfBundleGraph supports arbitrary OSN profile relations, sort_purity_guards OKFG004, HasIncoming, and dependencyClosure`` () =
    let bundle =
        BundleContent(
            "mem://osn",
            [ BundleFile("index.md", "---\nokf_version: \"0.3\"\ntitle: OSN Research\nosn_profile: \"open-science-network/v1\"\n---\n")
              BundleFile(
                  "claims/01-base.md",
                  "---\ntype: Claim\ntitle: Base Axiom\nsort: M\nstatus: stable\n---\n")
              BundleFile(
                  "claims/02-derived.md",
                  "---\ntype: Claim\ntitle: Derived Theorem\nsort: M\nstatus: stable\ndepends_on:\n  - claims/01-base.md\n---\n")
              BundleFile(
                  "claims/03-unproven.md",
                  "---\ntype: Claim\ntitle: Unproven Claim\nsort: T\nstatus: draft\ndepends_on:\n  - claims/02-derived.md\n---\n")
              BundleFile(
                  "proofs/02-derived-lean4.md",
                  "---\ntype: Proof\ntitle: Lean Proof\nsort: M\nstatus: stable\nprover: \"Lean 4\"\nproves: \"claims/02-derived.md\"\nfile: \"docs/external-chapter.md\"\n---\n")
              BundleFile(
                  "publications/paper.md",
                  "---\ntype: Publication\ntitle: Paper\nsort: M\nstatus: stable\nsections:\n  - heading: \"Main\"\n    nodes:\n      - claims/02-derived.md\n---\n") ])

    let graph = OkfBundleGraph.build ConceptFormatReader.Default bundle
    let rules =
        { BundleProfileRules.Default with
            ProfileName = Some "open-science-network/v1"
            SortPurityGuards = [ { SourceSort = "M"; ForbiddenDependencySorts = Set.ofList [ "T"; "M->T" ] } ]
            EnableAtlasContourCheck = false }

    let validRes = OkfBundleGraph.validateWithRules rules graph
    Assert.True validRes.IsValid

    // Unproven claims: type = Claim && NOT HasIncoming(Relation "proves")
    let unproven =
        OkfBundleGraph.filterConcepts
            (ConceptFilter.andAll
                [ ConceptFilter.eq "type" "Claim"
                  ConceptFilter.notFilter (ConceptFilter.HasIncoming(BundleEdgeKind.Relation "proves")) ])
            None
            graph
    Assert.Equal<string list>(
        [ "claims/01-base"; "claims/03-unproven" ],
        unproven |> List.map (fun c -> c.Id.Value))

    // External artifact file: docs/external-chapter.md resolves as External, not Missing
    let proofOut, _ = OkfBundleGraph.conceptConnections (ConceptId.Parse "proofs/02-derived-lean4") graph
    Assert.Contains(proofOut, fun b -> b.Edge.Kind = BundleEdgeKind.Relation "proves" && b.To = BundleNodeId.Concept "claims/02-derived")
    Assert.Contains(proofOut, fun b -> b.Edge.Kind = BundleEdgeKind.Relation "file" && b.To = BundleNodeId.External "docs/external-chapter.md")

    // Transitive topological closure of Publication walks sections.nodes -> depends_on (prerequisites first!)
    let closure = OkfBundleGraph.dependencyClosure false [] (ConceptId.Parse "publications/paper") graph
    Assert.Equal<string list>(
        [ "claims/01-base"; "claims/02-derived"; "publications/paper" ],
        closure |> List.map (fun c -> c.Id.Value))

    // Violating sort_purity_guards (M depending on T) triggers OKFG004
    let badBundle =
        BundleContent(
            "mem://osn-bad",
            [ BundleFile("index.md", "---\nokf_version: \"0.3\"\ntitle: Bad\n---\n")
              BundleFile("claims/t-node.md", "---\ntype: Claim\ntitle: T Node\nsort: T\n---\n")
              BundleFile("claims/m-bad.md", "---\ntype: Claim\ntitle: M Bad\nsort: M\ndepends_on:\n  - claims/t-node.md\n---\n") ])
    let badValidation = OkfBundleGraph.build ConceptFormatReader.Default badBundle |> OkfBundleGraph.validateWithRules rules
    Assert.False badValidation.IsValid
    Assert.Contains(badValidation.Issues, fun i -> i.Code = "OKFG004")
