namespace AgentNotes.Modeling

open System
open System.Collections
open System.Collections.Generic
open AIGuiders.Platform.Modeling.Graphs
open OpenKnowledgeFormat

/// <summary>Typed classification / domain hub node inside <see cref="OkfBundleGraph"/>.</summary>
[<RequireQualifiedAccess>]
type GraphFacet =
    | Kind of ConceptKind
    | Domain of string
    | World of WorldRef
    | Contour of Contour
    | Layer of MemoryLayer
    | Scope of ScopeId
    | Project of string
    | Field of key: string * value: string
    | Status of LifecycleStatus
    | Trust of TrustTier
    | Epistemic of EpistemicBasis

    member this.AsDisplayString =
        match this with
        | Kind k -> $"kind:{k.WireValue}"
        | Domain d -> $"domain:{d}"
        | World w -> $"world:{w.DottedId}"
        | Contour c -> $"contour:{c.WireValue}"
        | Layer l -> $"layer:{l.WireValue}"
        | Scope s -> $"scope:{s.Value}"
        | Project p -> $"project:{p}"
        | Field(k, v) -> $"field:{k}={v}"
        | Status st -> $"status:{st.ToString().ToLowerInvariant()}"
        | Trust tr -> $"trust:{tr}"
        | Epistemic eb -> $"epistemic:{eb.WireValue}"

/// <summary>Typed vertex identifier in an OKF bundle graph.</summary>
[<RequireQualifiedAccess>]
type BundleNodeId =
    | Concept of conceptPath: string
    | Reserved of relativePath: string
    | External of uri: string
    | Missing of rawTarget: string
    | Facet of GraphFacet

    member this.AsDisplayString =
        match this with
        | Concept p -> p
        | Reserved p -> p
        | External u -> u
        | Missing t -> $"missing:{t}"
        | Facet f -> f.AsDisplayString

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
    | TaxonomyHub

/// <summary>Rich node payload for a resolved OKF concept inside the bundle graph.</summary>
type ConceptNodeData =
    { Id: ConceptId
      Kind: ConceptKind
      Title: string
      Description: string option
      Status: LifecycleStatus
      Trust: TrustTier
      Tags: string list
      Atlas: AtlasProfile
      Extensions: IReadOnlyDictionary<string, obj | null> | null }

/// <summary>Typed vertex payload in an OKF bundle graph.</summary>
[<RequireQualifiedAccess>]
type BundleNode =
    | Concept of ConceptNodeData
    | Reserved of relativePath: string
    | External of uri: string
    | Missing of rawTarget: string
    | Facet of GraphFacet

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
    | Parent
    | HasFacet

[<RequireQualifiedAccess>]
module BundleEdgeKind =

    let isFacetEdge (kind: BundleEdgeKind) =
        match kind with
        | BundleEdgeKind.HasFacet -> true
        | _ -> false

    let parse (raw: string | null) : BundleEdgeKind option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            match raw.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "") with
            | "markdownlink" | "link" -> Some BundleEdgeKind.MarkdownLink
            | "autolink" -> Some BundleEdgeKind.AutoLink
            | "footnotecitation" | "footnote" -> Some BundleEdgeKind.FootnoteCitation
            | "sourceresource" | "source" | "sources" -> Some BundleEdgeKind.SourceResource
            | "supersededby" -> Some BundleEdgeKind.SupersededBy
            | "supersedes" -> Some BundleEdgeKind.Supersedes
            | "computationref" | "computation" -> Some BundleEdgeKind.ComputationRef
            | "executorref" | "executor" -> Some BundleEdgeKind.ExecutorRef
            | "attesterref" | "attester" -> Some BundleEdgeKind.AttesterRef
            | "dependson" | "depends" -> Some BundleEdgeKind.DependsOn
            | "relatedworld" -> Some BundleEdgeKind.RelatedWorld
            | "implementation" | "implementations" -> Some BundleEdgeKind.Implementation
            | "parent" -> Some BundleEdgeKind.Parent
            | "hasfacet" | "facet" -> Some BundleEdgeKind.HasFacet
            | _ -> None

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
        | BundleNode.Facet facet -> BundleNodeId.Facet facet

    let private sortOf (node: BundleNode) : BundleNodeSort =
        match node with
        | BundleNode.Reserved _ -> BundleNodeSort.ReservedFile
        | BundleNode.External _ -> BundleNodeSort.ExternalResource
        | BundleNode.Missing _ -> BundleNodeSort.MissingTarget
        | BundleNode.Facet _ -> BundleNodeSort.TaxonomyHub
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
                          Description = None
                          Status = LifecycleStatus.Stable
                          Trust = TrustTier.Unverified
                          Tags = []
                          Atlas = AtlasProfile.Empty
                          Extensions = null }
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
                      Description = None
                      Status = LifecycleStatus.Stable
                      Trust = TrustTier.Unverified
                      Tags = []
                      Atlas = AtlasProfile.Empty
                      Extensions = null }
            | None -> BundleNode.Missing trimmed
        | resolved -> resolved

    let private tryExtractScalarExtension (ext: IReadOnlyDictionary<string, obj | null> | null) (key: string) : string option =
        if isNull ext then None
        else
            match ext.TryGetValue(key) with
            | true, (:? string as s) when not (String.IsNullOrWhiteSpace s) -> Some(s.Trim())
            | _ -> None

    let rec private collectExtensionStrings (prefix: string) (value: obj | null) : (string * string) list =
        match value with
        | null -> []
        | :? string as s ->
            if String.IsNullOrWhiteSpace s then [] else [ prefix, s.Trim() ]
        | :? IDictionary as dict ->
            [ for entryObj in dict do
                  let entry = entryObj :?> DictionaryEntry
                  if not (isNull entry.Key) && not (isNull entry.Value) then
                      let k = (string entry.Key).Trim().ToLowerInvariant()
                      if k.Length > 0 then
                          let nextPrefix = if prefix.Length = 0 then k else $"{prefix}.{k}"
                          yield! collectExtensionStrings nextPrefix entry.Value ]
        | :? IEnumerable as seqObj ->
            [ for item in seqObj do
                  if not (isNull item) then
                      yield! collectExtensionStrings prefix item ]
        | other ->
            let s = string other
            if String.IsNullOrWhiteSpace s then [] else [ prefix, s.Trim() ]

    let private isReferenceLikeTarget (raw: string) : bool =
        let t = raw.Trim()
        if t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
           || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) then
            true
        else
            let withoutFragment =
                match t.IndexOf('#') with
                | idx when idx >= 0 -> t.Substring(0, idx)
                | _ -> t
            withoutFragment.EndsWith(".md", StringComparison.OrdinalIgnoreCase)

    let private skippedExtensionLinkPrefixes =
        Set.ofList [ "supersedes"; "superseded_by"; "depends_on"; "implementations"; "related_worlds" ]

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

        let parsedConceptPairs =
            parsedDocs
            |> List.map (fun (rel, id, doc, fm) ->
                let atlas = AtlasProfile.FromDocument doc
                let conceptKind =
                    ConceptKind.parse fm.Type
                    |> Option.defaultValue (ConceptKind.Custom "Concept")
                let title =
                    if String.IsNullOrWhiteSpace fm.Title then id.Value
                    else fm.Title.Trim()
                let description =
                    if String.IsNullOrWhiteSpace fm.Description then None
                    else Some(fm.Description.Trim())
                let tags =
                    match fm.Tags with
                    | null -> []
                    | t -> Seq.toList t
                let data =
                    { Id = id
                      Kind = conceptKind
                      Title = title
                      Description = description
                      Status = doc.GetLifecycleStatus()
                      Trust = doc.GetTrustTier()
                      Tags = tags
                      Atlas = atlas
                      Extensions = fm.Extensions }
                rel, doc, fm, data)

        let conceptNodes = parsedConceptPairs |> List.map (fun (_, _, _, data) -> BundleNode.Concept data)

        // Generic self-describing index: (type_lower, key_value_lower) -> ConceptNodeData
        // Matches e.g. type: Project + project: foo, or type: World + world: bar, without hardcoding type names.
        let typeKeyIndex =
            parsedConceptPairs
            |> List.choose (fun (_, _, fm, data) ->
                let typeKey = (if isNull fm.Type then "" else fm.Type).Trim().ToLowerInvariant()
                if typeKey.Length = 0 then None
                else
                    tryExtractScalarExtension fm.Extensions typeKey
                    |> Option.map (fun valStr -> (typeKey, valStr.ToLowerInvariant()), data))
            |> List.fold
                (fun acc (k, v) -> if Map.containsKey k acc then acc else Map.add k v acc)
                Map.empty

        let normWorld (w: WorldRef) : WorldRef =
            { World = w.World.Trim().ToLowerInvariant()
              Subworld = w.Subworld |> Option.map (fun s -> s.Trim().ToLowerInvariant()) }

        let normKind (k: ConceptKind) : ConceptKind =
            match k with
            | ConceptKind.Custom s -> ConceptKind.Custom(s.Trim().ToLowerInvariant())
            | other -> other

        let facetEdge (fromId: BundleNodeId) (kind: BundleEdgeKind) (fieldName: string) (facet: GraphFacet) =
            let node = BundleNode.Facet facet
            node,
            { From = fromId
              To = BundleNodeId.Facet facet
              Edge =
                { Kind = kind
                  FieldName = Some fieldName
                  Line = None
                  RawTarget = facet.AsDisplayString } }

        let edgePairs =
            parsedConceptPairs
            |> List.collect (fun (rel, doc, fm, data) ->
                let id = data.Id
                let fromId = BundleNodeId.Concept id.Value
                let links = doc.ExtractLinks()
                let atlas = data.Atlas
                let conceptKind = data.Kind |> normKind
                let typeKey = (if isNull fm.Type then "" else fm.Type).Trim().ToLowerInvariant()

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

                let extEntries =
                    if isNull fm.Extensions then []
                    else
                        [ for kv in fm.Extensions do
                              yield! collectExtensionStrings (kv.Key.Trim().ToLowerInvariant()) kv.Value ]

                let extLinkEdges =
                    extEntries
                    |> List.choose (fun (keyPath, valStr) ->
                        let rootKey = keyPath.Split('.').[0]
                        if Set.contains rootKey skippedExtensionLinkPrefixes then
                            None
                        elif isReferenceLikeTarget valStr then
                            let targetNode = resolveTargetNode bundle rel valStr true
                            let edge =
                                { Kind = BundleEdgeKind.MarkdownLink
                                  FieldName = Some keyPath
                                  Line = None
                                  RawTarget = valStr }
                            Some(targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })
                        else
                            None)

                let parentEdges =
                    match tryExtractScalarExtension fm.Extensions "parent" with
                    | Some parentVal ->
                        let targetNode =
                            match Map.tryFind (typeKey, parentVal.ToLowerInvariant()) typeKeyIndex with
                            | Some parentData -> BundleNode.Concept parentData
                            | None when isReferenceLikeTarget parentVal -> resolveTargetNode bundle rel parentVal true
                            | None -> resolveConceptRefNode bundle rel parentVal
                        let edge =
                            { Kind = BundleEdgeKind.Parent
                              FieldName = Some "parent"
                              Line = None
                              RawTarget = parentVal }
                        [ targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge } ]
                    | None -> []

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

                let extFieldFacetEdges =
                    extEntries
                    |> List.filter (fun (k, v) -> not (k.Contains('.')) && v.Length > 0 && v.Length <= 128)
                    |> List.map (fun (k, v) ->
                        facetEdge fromId BundleEdgeKind.HasFacet k (GraphFacet.Field(k, v.ToLowerInvariant())))

                let facetEdges =
                    [ yield facetEdge fromId BundleEdgeKind.HasFacet "type" (GraphFacet.Kind conceptKind)
                      yield facetEdge fromId BundleEdgeKind.HasFacet "status" (GraphFacet.Status data.Status)
                      yield facetEdge fromId BundleEdgeKind.HasFacet "trust" (GraphFacet.Trust data.Trust)
                      match atlas.Domain with
                      | Some d -> yield facetEdge fromId BundleEdgeKind.HasFacet "domain" (GraphFacet.Domain(d.Trim().ToLowerInvariant()))
                      | None -> ()
                      match atlas.World with
                      | Some w ->
                          let nw = normWorld w
                          yield facetEdge fromId BundleEdgeKind.HasFacet "world" (GraphFacet.World nw)
                          if nw.Subworld.IsSome then
                              yield facetEdge fromId BundleEdgeKind.HasFacet "world" (GraphFacet.World { World = nw.World; Subworld = None })
                      | None -> ()
                      for rw in atlas.RelatedWorlds do
                          let nrw = normWorld rw
                          yield facetEdge fromId BundleEdgeKind.RelatedWorld "related_worlds" (GraphFacet.World nrw)
                          if nrw.Subworld.IsSome then
                              yield facetEdge fromId BundleEdgeKind.RelatedWorld "related_worlds" (GraphFacet.World { World = nrw.World; Subworld = None })
                      match atlas.Contour with
                      | Some c -> yield facetEdge fromId BundleEdgeKind.HasFacet "contour" (GraphFacet.Contour c)
                      | None -> ()
                      match atlas.Layer with
                      | Some l -> yield facetEdge fromId BundleEdgeKind.HasFacet "layer" (GraphFacet.Layer l)
                      | None -> ()
                      match atlas.Scope with
                      | Some s -> yield facetEdge fromId BundleEdgeKind.HasFacet "scope" (GraphFacet.Scope(ScopeId(s.Value.Trim().ToLowerInvariant())))
                      | None -> ()
                      match atlas.Project with
                      | Some p -> yield facetEdge fromId BundleEdgeKind.HasFacet "project" (GraphFacet.Project(p.Trim().ToLowerInvariant()))
                      | None -> ()
                      match atlas.Epistemic with
                      | Some ep -> yield facetEdge fromId BundleEdgeKind.HasFacet "epistemic" (GraphFacet.Epistemic ep.Basis)
                      | None -> () ]

                linkEdges @ extLinkEdges @ parentEdges @ supersedesEdges @ dependsEdges @ implementationEdges @ facetEdges @ extFieldFacetEdges)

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
            | BundleEdgeKind.DependsOn
            | BundleEdgeKind.Parent -> true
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

    let private semanticGraph (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        Graph.filterEdges (fun b -> not (BundleEdgeKind.isFacetEdge b.Edge.Kind)) graph

    /// <summary>Extract the k-hop undirected neighborhood subgraph around a concept (semantic edges only).</summary>
    let sliceNeighborhood (maxHops: int) (conceptId: ConceptId) (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        semanticGraph graph
        |> GraphTraversal.sliceNeighborhood maxHops [ BundleNodeId.Concept conceptId.Value ]

    /// <summary>Find shortest directed path between two concepts inside the bundle graph (semantic edges only).</summary>
    let shortestConceptPath (fromId: ConceptId) (toId: ConceptId) (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        semanticGraph graph
        |> GraphTraversal.shortestPath
            TraversalDirection.Forward
            (BundleNodeId.Concept fromId.Value)
            (BundleNodeId.Concept toId.Value)

    /// <summary>Incoming and outgoing semantic edges for a concept node in the bundle graph.</summary>
    let conceptConnections (conceptId: ConceptId) (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) =
        let nodeId = BundleNodeId.Concept conceptId.Value
        let outgoing =
            Graph.outBindings nodeId graph
            |> Seq.filter (fun b -> not (BundleEdgeKind.isFacetEdge b.Edge.Kind))
            |> Seq.toList
        let incoming =
            Graph.inBindings nodeId graph
            |> Seq.filter (fun b -> not (BundleEdgeKind.isFacetEdge b.Edge.Kind))
            |> Seq.toList
        outgoing, incoming

    let private normalizeFacet (facet: GraphFacet) : GraphFacet =
        match facet with
        | GraphFacet.Kind (ConceptKind.Custom s) -> GraphFacet.Kind(ConceptKind.Custom(s.Trim().ToLowerInvariant()))
        | GraphFacet.Domain d -> GraphFacet.Domain(d.Trim().ToLowerInvariant())
        | GraphFacet.World w ->
            GraphFacet.World
                { World = w.World.Trim().ToLowerInvariant()
                  Subworld = w.Subworld |> Option.map (fun s -> s.Trim().ToLowerInvariant()) }
        | GraphFacet.Scope s -> GraphFacet.Scope(ScopeId(s.Value.Trim().ToLowerInvariant()))
        | GraphFacet.Project p -> GraphFacet.Project(p.Trim().ToLowerInvariant())
        | GraphFacet.Field(k, v) -> GraphFacet.Field(k.Trim().ToLowerInvariant(), v.Trim().ToLowerInvariant())
        | other -> other

    /// <summary>
    /// Project concept nodes by intersecting graph adjacency sets for facets, connected concepts, and edge kinds.
    /// </summary>
    let projectConcepts
        (facets: GraphFacet list)
        (connectedTo: BundleNodeId option)
        (edgeKind: BundleEdgeKind option)
        (subdir: string option)
        (textQuery: string option)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptNodeData list =
        let facetSets =
            facets
            |> List.map (fun f ->
                Graph.inNeighbors (BundleNodeId.Facet(normalizeFacet f)) graph
                |> Set.ofList)

        let connectedSets =
            match connectedTo with
            | None -> []
            | Some targetId ->
                [ (Graph.outNeighbors targetId graph @ Graph.inNeighbors targetId graph)
                  |> Set.ofList ]

        let edgeKindSets =
            match edgeKind with
            | None -> []
            | Some ek ->
                let matchingEndpoints =
                    graph.Bindings
                    |> Seq.filter (fun b -> b.Edge.Kind = ek)
                    |> Seq.collect (fun b -> [ b.From; b.To ])
                    |> Set.ofSeq
                [ matchingEndpoints ]

        let constraintSets = facetSets @ connectedSets @ edgeKindSets

        let candidateIds : BundleNodeId seq =
            if List.isEmpty constraintSets then
                graph.Nodes.Keys :> BundleNodeId seq
            else
                Set.intersectMany constraintSets :> BundleNodeId seq

        let subWant =
            subdir
            |> Option.map (fun s -> s.Trim().Replace('\\', '/').Trim('/'))
            |> Option.filter (fun s -> s.Length > 0 && s <> ".")

        let textWant =
            textQuery
            |> Option.map (fun s -> s.Trim())
            |> Option.filter (fun s -> s.Length > 0)

        candidateIds
        |> Seq.choose (fun id ->
            match Graph.tryFindNode id graph with
            | Some(BundleNode.Concept c) -> Some c
            | _ -> None)
        |> Seq.filter (fun c ->
            let okSubdir =
                match subWant with
                | None -> true
                | Some dir ->
                    c.Id.Value.Equals(dir, StringComparison.OrdinalIgnoreCase)
                    || c.Id.Value.StartsWith($"{dir}/", StringComparison.OrdinalIgnoreCase)
            let okText =
                match textWant with
                | None -> true
                | Some q ->
                    c.Id.Value.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (c.Description |> Option.exists (fun d -> d.Contains(q, StringComparison.OrdinalIgnoreCase)))
            okSubdir && okText)
        |> Seq.sortBy (fun c -> c.Status, c.Id.Value)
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
