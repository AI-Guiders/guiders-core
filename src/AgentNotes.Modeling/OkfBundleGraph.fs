namespace AgentNotes.Modeling

open System
open AIGuiders.Platform.Modeling.Graphs
open OpenKnowledgeFormat

/// <summary>Typed vertex identifier in an OKF bundle graph.</summary>
[<RequireQualifiedAccess>]
type BundleNodeId =
    | Concept of conceptPath: string
    | Reserved of relativePath: string
    | External of uri: string
    | Missing of rawTarget: string

    member this.AsDisplayString =
        match this with
        | Concept p -> p
        | Reserved p -> p
        | External u -> u
        | Missing t -> $"missing:{t}"

/// <summary>Node kind for declarative sort-law checks.</summary>
[<RequireQualifiedAccess>]
type BundleNodeSort =
    | PersonalConcept
    | GroupConcept
    | PublicConcept
    | UnscopedConcept
    | ReservedFile
    | ExternalResource
    | MissingTarget

/// <summary>Rich node payload for a resolved OKF concept inside the bundle graph.</summary>
type ConceptNodeData =
    { Id: ConceptId
      Kind: ConceptKind
      Title: string
      Status: LifecycleStatus
      Trust: TrustTier
      Tags: string list
      Atlas: AtlasProfile }

/// <summary>Typed vertex payload in an OKF bundle graph.</summary>
[<RequireQualifiedAccess>]
type BundleNode =
    | Concept of ConceptNodeData
    | Reserved of relativePath: string
    | External of uri: string
    | Missing of rawTarget: string

/// <summary>Semantic relationship kinds between OKF concepts and resources.</summary>
[<RequireQualifiedAccess>]
type BundleEdgeKind =
    | MarkdownLink
    | AutoLink
    | FootnoteCitation
    | SourceResource
    | SupersededBy
    | Supersedes
    | ComputationRef
    | ExecutorRef
    | AttesterRef
    | DependsOn
    | RelatedWorld
    | Implementation

/// <summary>Typed directed edge inside an OKF bundle graph.</summary>
type BundleEdge =
    { Kind: BundleEdgeKind
      FieldName: string option
      Line: int option
      RawTarget: string }

/// <summary>
/// Pure functional graph model over an OKF v0.3 bundle powered by <c>AIGuiders.Platform.Modeling.Graphs</c>
/// (ADR 022 + ADR 026 + ADR 028). Zero filesystem IO.
/// </summary>
[<RequireQualifiedAccess>]
module OkfBundleGraph =

    let private nodeIdOf (node: BundleNode) : BundleNodeId =
        match node with
        | BundleNode.Concept data -> BundleNodeId.Concept data.Id.Value
        | BundleNode.Reserved path -> BundleNodeId.Reserved path
        | BundleNode.External uri -> BundleNodeId.External uri
        | BundleNode.Missing target -> BundleNodeId.Missing target

    let private sortOf (node: BundleNode) : BundleNodeSort =
        match node with
        | BundleNode.Reserved _ -> BundleNodeSort.ReservedFile
        | BundleNode.External _ -> BundleNodeSort.ExternalResource
        | BundleNode.Missing _ -> BundleNodeSort.MissingTarget
        | BundleNode.Concept data ->
            match data.Atlas.Contour with
            | Some c when Contour.isPersonal c -> BundleNodeSort.PersonalConcept
            | Some Contour.Group -> BundleNodeSort.GroupConcept
            | Some Contour.Public -> BundleNodeSort.PublicConcept
            | _ -> BundleNodeSort.UnscopedConcept

    let private classifyEdgeKind (target: ConceptLinkTarget) : BundleEdgeKind =
        match target.Origin, target.FieldName with
        | ConceptLinkOrigin.AutoLink, _ -> BundleEdgeKind.AutoLink
        | ConceptLinkOrigin.MarkdownLink, _ -> BundleEdgeKind.MarkdownLink
        | ConceptLinkOrigin.PathField, "superseded_by" -> BundleEdgeKind.SupersededBy
        | ConceptLinkOrigin.PathField, "computation" -> BundleEdgeKind.ComputationRef
        | ConceptLinkOrigin.PathField, "executor.resource" -> BundleEdgeKind.ExecutorRef
        | ConceptLinkOrigin.PathField, "attester.resource" -> BundleEdgeKind.AttesterRef
        | ConceptLinkOrigin.PathField, f when not (isNull f) && f.StartsWith("sources[", StringComparison.Ordinal) ->
            BundleEdgeKind.SourceResource
        | ConceptLinkOrigin.PathField, _ -> BundleEdgeKind.MarkdownLink

    let private resolveTargetNode (bundle: BundleContent) (sourceRelPath: string) (rawTarget: string) (isPathField: bool) : BundleNode =
        let res = BundlePathResolver.ResolveInBundle(bundle, sourceRelPath, rawTarget, isPathField, allowRootFallback = true)
        match res.Kind with
        | PathResolutionKind.External ->
            BundleNode.External(rawTarget.Trim())
        | PathResolutionKind.Found
        | PathResolutionKind.FallbackRoot when not (isNull res.FullPath) ->
            let rel = res.FullPath
            if rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && bundle.KnownFilePaths.Contains rel then
                let fileName = rel.Split('/') |> Array.last
                if String.Equals(fileName, "index.md", StringComparison.Ordinal)
                   || String.Equals(fileName, "log.md", StringComparison.Ordinal) then
                    BundleNode.Reserved rel
                else
                    BundleNode.Concept
                        { Id = ConceptId.FromRelativePath rel
                          Kind = ConceptKind.Custom "Concept"
                          Title = rel
                          Status = LifecycleStatus.Stable
                          Trust = TrustTier.Unverified
                          Tags = []
                          Atlas = AtlasProfile.Empty }
            else
                BundleNode.Reserved rel
        | _ ->
            BundleNode.Missing(rawTarget.Trim())

    let private resolveConceptRefNode (bundle: BundleContent) (sourceRelPath: string) (rawRef: string) : BundleNode =
        let trimmed = rawRef.Trim()
        let asConceptCandidate =
            if trimmed.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then trimmed
            else $"{trimmed}.md"

        let direct = resolveTargetNode bundle sourceRelPath asConceptCandidate true
        match direct with
        | BundleNode.Missing _ ->
            let matchedRel =
                bundle.KnownFilePaths
                |> Seq.tryFind (fun p ->
                    p.EndsWith($"/{asConceptCandidate}", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(p, asConceptCandidate, StringComparison.OrdinalIgnoreCase))
            match matchedRel with
            | Some rel ->
                BundleNode.Concept
                    { Id = ConceptId.FromRelativePath rel
                      Kind = ConceptKind.Custom "Concept"
                      Title = rel
                      Status = LifecycleStatus.Stable
                      Trust = TrustTier.Unverified
                      Tags = []
                      Atlas = AtlasProfile.Empty }
            | None -> BundleNode.Missing trimmed
        | resolved -> resolved

    /// <summary>
    /// Build an indexed directed multigraph from an in-memory <see cref="BundleContent"/>
    /// and an <see cref="IConceptFormatReader"/> (zero filesystem IO).
    /// </summary>
    let build (reader: IConceptFormatReader) (bundle: BundleContent) : Graph<BundleNodeId, BundleNode, BundleEdge> =
        let parsedDocs =
            bundle.Files
            |> Seq.choose (fun file ->
                let rel = file.RelativePath.Replace('\\', '/').TrimStart('/')
                let fileName = rel.Split('/') |> Array.last
                if String.Equals(fileName, "index.md", StringComparison.Ordinal)
                   || String.Equals(fileName, "log.md", StringComparison.Ordinal) then
                    None
                else
                    try
                        let id = ConceptId.FromRelativePath rel
                        let doc = reader.Read(file.Content, id)
                        let fm = doc.Frontmatter
                        if doc.IsConcept && not (isNull fm) then
                            Some(rel, id, doc, fm)
                        else
                            None
                    with _ -> None)
            |> Seq.toList

        let conceptNodes =
            parsedDocs
            |> List.map (fun (_, id, doc, fm) ->
                let atlas = AtlasProfile.FromDocument doc
                let conceptKind =
                    ConceptKind.parse fm.Type
                    |> Option.defaultValue (ConceptKind.Custom "Concept")
                let title =
                    if String.IsNullOrWhiteSpace fm.Title then id.Value
                    else fm.Title.Trim()
                let tags =
                    match fm.Tags with
                    | null -> []
                    | t -> Seq.toList t
                BundleNode.Concept
                    { Id = id
                      Kind = conceptKind
                      Title = title
                      Status = doc.GetLifecycleStatus()
                      Trust = doc.GetTrustTier()
                      Tags = tags
                      Atlas = atlas })

        let edgePairs =
            parsedDocs
            |> List.collect (fun (rel, id, doc, _) ->
                let fromId = BundleNodeId.Concept id.Value
                let links = doc.ExtractLinks()
                let atlas = AtlasProfile.FromDocument doc

                let linkEdges =
                    links.Targets
                    |> Seq.map (fun target ->
                        let isPathField = target.Origin = ConceptLinkOrigin.PathField
                        let targetNode = resolveTargetNode bundle rel target.Target isPathField
                        let toId = nodeIdOf targetNode
                        let edge =
                            { Kind = classifyEdgeKind target
                              FieldName = Option.ofObj target.FieldName
                              Line = Option.ofNullable target.Line1Based
                              RawTarget = target.Target }
                        targetNode, { From = fromId; To = toId; Edge = edge })
                    |> Seq.toList

                let supersedesEdges =
                    atlas.Supersedes
                    |> List.map (fun uri ->
                        let rawTarget = uri.OriginalString
                        let targetNode = resolveConceptRefNode bundle rel rawTarget
                        let edge =
                            { Kind = BundleEdgeKind.Supersedes
                              FieldName = Some "supersedes"
                              Line = None
                              RawTarget = rawTarget }
                        targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })

                let dependsEdges =
                    atlas.DependsOn
                    |> List.map (fun uri ->
                        let rawTarget = uri.OriginalString
                        let targetNode = resolveConceptRefNode bundle rel rawTarget
                        let edge =
                            { Kind = BundleEdgeKind.DependsOn
                              FieldName = Some "depends_on"
                              Line = None
                              RawTarget = rawTarget }
                        targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })

                let implementationEdges =
                    atlas.Implementations
                    |> List.map (fun uri ->
                        let rawTarget = uri.OriginalString
                        let targetNode = resolveTargetNode bundle rel rawTarget true
                        let edge =
                            { Kind = BundleEdgeKind.Implementation
                              FieldName = Some "implementations"
                              Line = None
                              RawTarget = rawTarget }
                        targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })

                linkEdges @ supersedesEdges @ dependsEdges @ implementationEdges)

        let stubTargets =
            edgePairs
            |> List.map fst
            |> List.fold
                (fun acc node ->
                    let id = nodeIdOf node
                    if Map.containsKey id acc then acc else Map.add id node acc)
                Map.empty

        let mergedNodes =
            conceptNodes
            |> List.fold (fun acc node -> Map.add (nodeIdOf node) node acc) stubTargets
            |> Map.values

        let bindings = edgePairs |> List.map snd

        Graph.ofBindings nodeIdOf mergedNodes bindings

    /// <summary>Validate structural graph invariants: closed endpoints, no lifecycle/dependency cycles, and contour isolation.</summary>
    let validate (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) : GraphValidationResult<BundleNodeId, BundleEdge> =
        let isLifecycleCycleEdge (b: EdgeBinding<BundleNodeId, BundleEdge>) =
            match b.Edge.Kind with
            | BundleEdgeKind.SupersededBy
            | BundleEdgeKind.Supersedes
            | BundleEdgeKind.DependsOn -> true
            | _ -> false

        let checkContourBoundary (_kind: BundleEdgeKind) (binding: EdgeBinding<BundleNodeId, BundleEdge>) (fromSort: BundleNodeSort) (toSort: BundleNodeSort) =
            match fromSort, toSort with
            | BundleNodeSort.PublicConcept, BundleNodeSort.PersonalConcept ->
                Error $"Public concept '{binding.From.AsDisplayString}' references personal concept '{binding.To.AsDisplayString}'."
            | _ -> Ok()

        GraphValidation.validateAll
            [ GraphValidation.requireClosedEndpoints "OKFG001"
              GraphValidation.forbidCycles "OKFG002" isLifecycleCycleEdge
              GraphValidation.validateEdgeSortsWith
                  "OKFG003"
                  (fun _ nodeOpt -> nodeOpt |> Option.map sortOf)
                  (fun e -> e.Kind)
                  checkContourBoundary ]
            graph

    /// <summary>Extract the k-hop undirected neighborhood subgraph around a concept.</summary>
    let sliceNeighborhood (maxHops: int) (conceptId: ConceptId) (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        GraphTraversal.sliceNeighborhood maxHops [ BundleNodeId.Concept conceptId.Value ] graph

    /// <summary>Find shortest directed path between two concepts inside the bundle graph.</summary>
    let shortestConceptPath (fromId: ConceptId) (toId: ConceptId) (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        GraphTraversal.shortestPath
            TraversalDirection.Forward
            (BundleNodeId.Concept fromId.Value)
            (BundleNodeId.Concept toId.Value)
            graph

    /// <summary>Incoming and outgoing edges for a concept node in the bundle graph.</summary>
    let conceptConnections (conceptId: ConceptId) (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        let nodeId = BundleNodeId.Concept conceptId.Value
        let outgoing = Graph.outBindings nodeId graph |> List.ofSeq
        let incoming = Graph.inBindings nodeId graph |> List.ofSeq
        outgoing, incoming

    /// <summary>Query typed concept nodes by optional structured fields (pure over the graph).</summary>
    let queryConcepts
        (kindFilter: ConceptKind option)
        (worldFilter: WorldRef option)
        (contourFilter: Contour option)
        (layerFilter: MemoryLayer option)
        (statusFilter: LifecycleStatus option)
        (subdirFilter: string option)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptNodeData list =
        let subWant =
            subdirFilter
            |> Option.map (fun s -> s.Trim().Replace('\\', '/').Trim('/'))
            |> Option.filter (fun s -> s.Length > 0 && s <> ".")

        graph.Nodes.Values
        |> Seq.choose (function
            | BundleNode.Concept c -> Some c
            | _ -> None)
        |> Seq.filter (fun c ->
            let okKind =
                match kindFilter with
                | None -> true
                | Some k -> ConceptKind.equals k c.Kind
            let okWorld =
                match worldFilter with
                | None -> true
                | Some qw ->
                    match c.Atlas.World with
                    | Some tw -> WorldRef.matches qw tw
                    | None -> false
            let okContour =
                match contourFilter with
                | None -> true
                | Some cf -> c.Atlas.Contour = Some cf
            let okLayer =
                match layerFilter with
                | None -> true
                | Some lf -> c.Atlas.Layer = Some lf
            let okStatus =
                match statusFilter with
                | None -> true
                | Some st -> c.Status = st
            let okSubdir =
                match subWant with
                | None -> true
                | Some dir ->
                    c.Id.Value.Equals(dir, StringComparison.OrdinalIgnoreCase)
                    || c.Id.Value.StartsWith($"{dir}/", StringComparison.OrdinalIgnoreCase)
            okKind && okWorld && okContour && okLayer && okStatus && okSubdir)
        |> Seq.sortBy (fun c -> c.Id.Value)
        |> Seq.toList

    /// <summary>Render a subgraph or full bundle graph to deterministic Mermaid syntax.</summary>
    let toMermaid (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) : string =
        let labelFn (id: BundleNodeId) (node: BundleNode) =
            match node with
            | BundleNode.Concept data -> $"{data.Id.Value}\\n[{data.Kind.WireValue}]"
            | _ -> id.AsDisplayString

        let opts =
            { GraphProjection.defaultMermaidOptions labelFn with
                EdgeLabel = Some(fun b -> Some(string b.Edge.Kind)) }
        GraphProjection.toMermaid opts graph
