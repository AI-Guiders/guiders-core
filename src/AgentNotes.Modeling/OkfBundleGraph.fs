namespace AgentNotes.Modeling

open System
open System.Collections
open System.Collections.Generic
open System.Threading.Tasks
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
    | Relation of fieldName: string

    member this.WireName =
        match this with
        | MarkdownLink -> "MarkdownLink"
        | AutoLink -> "AutoLink"
        | FootnoteCitation -> "FootnoteCitation"
        | SourceResource -> "SourceResource"
        | SupersededBy -> "SupersededBy"
        | Supersedes -> "Supersedes"
        | ComputationRef -> "ComputationRef"
        | ExecutorRef -> "ExecutorRef"
        | AttesterRef -> "AttesterRef"
        | DependsOn -> "DependsOn"
        | RelatedWorld -> "RelatedWorld"
        | Implementation -> "Implementation"
        | Parent -> "Parent"
        | HasFacet -> "HasFacet"
        | Relation fieldName -> fieldName

[<RequireQualifiedAccess>]
module BundleEdgeKind =

    let isFacetEdge (kind: BundleEdgeKind) =
        match kind with
        | BundleEdgeKind.HasFacet -> true
        | _ -> false

    let wireName (kind: BundleEdgeKind) = kind.WireName

    let parse (raw: string | null) : BundleEdgeKind option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            let trimmed = raw.Trim()
            match trimmed.ToLowerInvariant().Replace("-", "").Replace("_", "") with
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
            | _ ->
                let norm = trimmed.ToLowerInvariant()
                if norm |> Seq.forall (fun ch -> Char.IsLetterOrDigit ch || ch = '_' || ch = '-' || ch = '.') then
                    Some(BundleEdgeKind.Relation norm)
                else
                    None

/// <summary>Declarative sort-purity rule from <c>profile.json</c> (e.g. <c>M</c> cannot depend on <c>T</c> or <c>M-&gt;T</c>).</summary>
type SortPurityGuard =
    { SourceSort: string
      ForbiddenDependencySorts: Set<string> }

/// <summary>Declarative bundle profile validation rules applicable across Atlas, OSN, and custom OKF profiles.</summary>
type BundleProfileRules =
    { ProfileName: string option
      SortField: string
      SortPurityGuards: SortPurityGuard list
      EnableAtlasContourCheck: bool }

    static member Default =
        { ProfileName = None
          SortField = "sort"
          SortPurityGuards = []
          EnableAtlasContourCheck = true }

/// <summary>Typed directed edge inside an OKF bundle graph.</summary>
type BundleEdge =
    { Kind: BundleEdgeKind
      FieldName: string option
      Line: int option
      RawTarget: string }

/// <summary>
/// Per-file parsed OKF concept representation independent of other bundle files.
/// Enables parallel parsing and incremental graph rebuilds when only a few files change.
/// </summary>
type PreparedConcept =
    { RelativePath: string
      TypeKey: string
      Data: ConceptNodeData
      Links: ConceptLinks
      ExtEntries: (string * string) list
      ParentRef: string option }

/// <summary>Comparison operator for concept field predicates.</summary>
[<RequireQualifiedAccess>]
type ConceptFieldOp =
    | Eq
    | Neq
    | In
    | Contains
    | Exists

/// <summary>Boolean query expression over OKF bundle concepts, YAML fields, tags, and graph edges.</summary>
[<RequireQualifiedAccess>]
type ConceptFilter =
    | MatchAll
    | MatchNone
    | Facet of GraphFacet
    | Field of key: string * op: ConceptFieldOp * values: string list
    | Tag of value: string
    | ConnectedTo of target: BundleNodeId * edgeKind: BundleEdgeKind option
    | OutgoingTo of target: BundleNodeId * edgeKind: BundleEdgeKind option
    | IncomingFrom of source: BundleNodeId * edgeKind: BundleEdgeKind option
    | EdgeKind of BundleEdgeKind
    | HasOutgoing of BundleEdgeKind
    | HasIncoming of BundleEdgeKind
    | Subdir of string
    | And of ConceptFilter list
    | Or of ConceptFilter list
    | Not of ConceptFilter

[<RequireQualifiedAccess>]
module ConceptFilter =

    let eq (key: string) (value: string) =
        ConceptFilter.Field(key, ConceptFieldOp.Eq, [ value ])

    let neq (key: string) (value: string) =
        ConceptFilter.Field(key, ConceptFieldOp.Neq, [ value ])

    let inValues (key: string) (values: seq<string>) =
        ConceptFilter.Field(key, ConceptFieldOp.In, Seq.toList values)

    let contains (key: string) (needle: string) =
        ConceptFilter.Field(key, ConceptFieldOp.Contains, [ needle ])

    let exists (key: string) =
        ConceptFilter.Field(key, ConceptFieldOp.Exists, [])

    let andAll (filters: seq<ConceptFilter>) =
        ConceptFilter.And(Seq.toList filters)

    let orAny (filters: seq<ConceptFilter>) =
        ConceptFilter.Or(Seq.toList filters)

    let notFilter (filter: ConceptFilter) =
        ConceptFilter.Not filter

/// <summary>Result of resolving a concept identifier, alias, or relative path against a <see cref="BundleFileIndex"/>.</summary>
[<RequireQualifiedAccess>]
type ConceptRefResolution =
    | Resolved of ConceptNodeData
    | Ambiguous of ConceptNodeData list
    | NotFound

/// <summary>Vertex identifier in the recursive bundle file and concept index graph.</summary>
[<RequireQualifiedAccess>]
type FileIndexNodeId =
    | Dir of normPath: string
    | File of normPath: string
    | Concept of normId: string
    | DirName of normName: string
    | FileStem of normName: string
    | TypeKey of typeKey: string * normValue: string
    | Identifier of normValue: string

/// <summary>Vertex payload in the recursive bundle file and concept index graph.</summary>
[<RequireQualifiedAccess>]
type FileIndexNode =
    | Dir of relativePath: string * name: string
    | File of relativePath: string * name: string * isReserved: bool
    | Concept of ConceptNodeData
    | DirNameHub of normName: string
    | FileStemHub of normName: string
    | TypeKeyHub of typeKey: string * normValue: string
    | IdentifierHub of normValue: string

/// <summary>Directed relationship inside the recursive bundle file and concept index graph.</summary>
[<RequireQualifiedAccess>]
type FileIndexEdgeKind =
    | ContainsDir of segmentNorm: string
    | ContainsFile of segmentNorm: string
    | DefaultReadme
    | DefinesConcept
    | HasDirName
    | HasFileStem
    | HasTypeKey
    | HasIdentifier

/// <summary>Directed edge payload in the recursive bundle file and concept index graph.</summary>
type FileIndexEdge =
    { IndexKind: FileIndexEdgeKind }

/// <summary>Recursive directory tree and concept lookup index modeled as a typed <see cref="Graph{Id, Node, Edge}"/>.</summary>
type BundleFileIndex = Graph<FileIndexNodeId, FileIndexNode, FileIndexEdge>

/// <summary>Bundled semantic graph paired with its recursive file and concept index graph.</summary>
type BuiltBundleGraph =
    { Graph: Graph<BundleNodeId, BundleNode, BundleEdge>
      FileIndex: BundleFileIndex }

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

    let private tryExtractScalarExtension (ext: IReadOnlyDictionary<string, obj | null> | null) (key: string) : string option =
        if isNull ext then None
        else
            match ext.TryGetValue(key) with
            | true, (:? string as s) when not (String.IsNullOrWhiteSpace s) -> Some(s.Trim())
            | _ -> None

    let private tryExtractStringListExtension (ext: IReadOnlyDictionary<string, obj | null> | null) (key: string) : string list =
        if isNull ext then []
        else
            match ext.TryGetValue(key) with
            | true, (:? string as s) ->
                if String.IsNullOrWhiteSpace s then [] else [ s.Trim() ]
            | true, (:? IEnumerable as seqObj) ->
                [ for item in seqObj do
                      match item with
                      | :? string as s when not (String.IsNullOrWhiteSpace s) -> yield s.Trim()
                      | null -> ()
                      | other ->
                          let s = string other
                          if not (String.IsNullOrWhiteSpace s) then yield s.Trim() ]
            | _ -> []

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
        Set.ofList [ "parent"; "supersedes"; "superseded_by"; "depends_on"; "implementations"; "related_worlds" ]

    let private semanticConceptRefFields =
        Set.ofList
            [ "relates"
              "relates_to"
              "related"
              "blocks"
              "blocked_by"
              "references"
              "see_also"
              "proves"
              "solves"
              "verifies"
              "states"
              "sort_m"
              "sort_t"
              "entity"
              "plan" ]

    let private externalArtifactFields =
        Set.ofList [ "file"; "code_ref"; "dataset"; "url"; "source_url" ]

    let private schemeRegex =
        System.Text.RegularExpressions.Regex(
            @"^[A-Za-z][A-Za-z0-9+.-]*:",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant
            ||| System.Text.RegularExpressions.RegexOptions.Compiled)

    let private fileIndexNodeIdOf (node: FileIndexNode) : FileIndexNodeId =
        match node with
        | FileIndexNode.Dir(rel, _) -> FileIndexNodeId.Dir(rel.ToLowerInvariant())
        | FileIndexNode.File(rel, _, _) -> FileIndexNodeId.File(rel.ToLowerInvariant())
        | FileIndexNode.Concept c -> FileIndexNodeId.Concept(c.Id.Value.ToLowerInvariant())
        | FileIndexNode.DirNameHub n -> FileIndexNodeId.DirName n
        | FileIndexNode.FileStemHub n -> FileIndexNodeId.FileStem n
        | FileIndexNode.TypeKeyHub(k, v) -> FileIndexNodeId.TypeKey(k, v)
        | FileIndexNode.IdentifierHub v -> FileIndexNodeId.Identifier v

    let private isReservedFileName (fileName: string) =
        String.Equals(fileName, "index.md", StringComparison.Ordinal)
        || String.Equals(fileName, "log.md", StringComparison.Ordinal)

    let private buildFileIndexCore
        (knownDirs: seq<string>)
        (knownFiles: seq<string>)
        (concepts: seq<ConceptNodeData>)
        : BundleFileIndex =
        let nodes = Dictionary<FileIndexNodeId, FileIndexNode>()
        let bindings = ResizeArray<EdgeBinding<FileIndexNodeId, FileIndexEdge>>()
        let seenEdges = HashSet<FileIndexNodeId * FileIndexNodeId * FileIndexEdgeKind>()

        let addNode (node: FileIndexNode) =
            let id = fileIndexNodeIdOf node
            match node with
            | FileIndexNode.Concept _ -> nodes.[id] <- node
            | _ ->
                if not (nodes.ContainsKey id) then
                    nodes.[id] <- node

        let addEdge (fromId: FileIndexNodeId) (toId: FileIndexNodeId) (kind: FileIndexEdgeKind) =
            if seenEdges.Add((fromId, toId, kind)) then
                bindings.Add({ From = fromId; To = toId; Edge = { IndexKind = kind } })

        addNode (FileIndexNode.Dir("", ""))

        let ensureDirChain (rawDir: string) : FileIndexNodeId =
            let clean =
                if isNull rawDir then ""
                else rawDir.Replace('\\', '/').Trim('/')
            if clean.Length = 0 then
                FileIndexNodeId.Dir ""
            else
                let mutable parentId = FileIndexNodeId.Dir ""
                let mutable accPath = ""
                for seg in clean.Split('/', StringSplitOptions.RemoveEmptyEntries) do
                    let nextPath = if accPath.Length = 0 then seg else $"{accPath}/{seg}"
                    let segNorm = seg.ToLowerInvariant()
                    let dirNode = FileIndexNode.Dir(nextPath, seg)
                    let dirId = fileIndexNodeIdOf dirNode
                    addNode dirNode
                    addEdge parentId dirId (FileIndexEdgeKind.ContainsDir segNorm)

                    let dirNameHub = FileIndexNode.DirNameHub segNorm
                    let dirNameId = fileIndexNodeIdOf dirNameHub
                    addNode dirNameHub
                    addEdge dirNameId dirId FileIndexEdgeKind.HasDirName

                    parentId <- dirId
                    accPath <- nextPath
                parentId

        let ensureFile (rawFile: string) : FileIndexNodeId * FileIndexNodeId * string =
            let rel =
                if isNull rawFile then ""
                else rawFile.Replace('\\', '/').TrimStart('/')
            let slash = rel.LastIndexOf('/')
            let parentDir = if slash > 0 then rel.Substring(0, slash) else ""
            let fileName = if slash >= 0 then rel.Substring(slash + 1) else rel
            let parentDirId = ensureDirChain parentDir
            let fileNode = FileIndexNode.File(rel, fileName, isReservedFileName fileName)
            let fileId = fileIndexNodeIdOf fileNode
            addNode fileNode
            addEdge parentDirId fileId (FileIndexEdgeKind.ContainsFile(fileName.ToLowerInvariant()))
            parentDirId, fileId, fileName

        for dirPath in knownDirs do
            if not (String.IsNullOrWhiteSpace dirPath) then
                ensureDirChain dirPath |> ignore

        for filePath in knownFiles do
            if not (String.IsNullOrWhiteSpace filePath) then
                ensureFile filePath |> ignore

        let sortedConcepts =
            concepts
            |> Seq.sortWith (fun a b -> String.Compare(a.Id.Value, b.Id.Value, StringComparison.Ordinal))
            |> Seq.toList

        for c in sortedConcepts do
            let rel = c.Id.ToRelativeFilePath()
            let parentDirId, fileId, fileName = ensureFile rel
            let conceptNode = FileIndexNode.Concept c
            let conceptId = fileIndexNodeIdOf conceptNode
            addNode conceptNode
            addEdge fileId conceptId FileIndexEdgeKind.DefinesConcept

            if String.Equals(fileName, "README.md", StringComparison.OrdinalIgnoreCase) then
                addEdge parentDirId conceptId FileIndexEdgeKind.DefaultReadme

            let typeKey = c.Kind.WireValue.Trim().ToLowerInvariant()
            if typeKey.Length > 0 then
                match tryExtractScalarExtension c.Extensions typeKey with
                | Some valStr ->
                    let valNorm = valStr.ToLowerInvariant()
                    let tkNode = FileIndexNode.TypeKeyHub(typeKey, valNorm)
                    addNode tkNode
                    addEdge (fileIndexNodeIdOf tkNode) conceptId FileIndexEdgeKind.HasTypeKey

                    let idNode = FileIndexNode.IdentifierHub valNorm
                    addNode idNode
                    addEdge (fileIndexNodeIdOf idNode) conceptId FileIndexEdgeKind.HasIdentifier
                | None -> ()

            for alias in tryExtractStringListExtension c.Extensions "aliases" do
                let aliasNorm = alias.ToLowerInvariant()
                let idNode = FileIndexNode.IdentifierHub aliasNorm
                addNode idNode
                addEdge (fileIndexNodeIdOf idNode) conceptId FileIndexEdgeKind.HasIdentifier

            if fileName.Length > 0 then
                let fnNorm = fileName.ToLowerInvariant()
                let fnNode = FileIndexNode.FileStemHub fnNorm
                addNode fnNode
                addEdge (fileIndexNodeIdOf fnNode) conceptId FileIndexEdgeKind.HasFileStem

                if not (String.Equals(fileName, "README.md", StringComparison.OrdinalIgnoreCase)) then
                    let stem =
                        if fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then
                            fileName.Substring(0, fileName.Length - 3)
                        else
                            fileName
                    if stem.Length > 0 then
                        let stemNode = FileIndexNode.FileStemHub(stem.ToLowerInvariant())
                        addNode stemNode
                        addEdge (fileIndexNodeIdOf stemNode) conceptId FileIndexEdgeKind.HasFileStem

        Graph.ofBindings fileIndexNodeIdOf nodes.Values bindings

    /// <summary>
    /// Build a recursive directory-tree and concept-lookup <see cref="BundleFileIndex"/> graph
    /// from a <see cref="BundleContent"/> and prepared concepts.
    /// </summary>
    let buildFileIndex (bundle: BundleContent) (prepared: seq<PreparedConcept>) : BundleFileIndex =
        buildFileIndexCore
            bundle.KnownDirectoryPaths
            bundle.KnownFilePaths
            (prepared |> Seq.map (fun p -> p.Data))

    /// <summary>
    /// Build a <see cref="BundleFileIndex"/> graph from the concept and reserved-file nodes
    /// of an already-built <see cref="OkfBundleGraph"/>.
    /// </summary>
    let buildFileIndexFromGraph (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) : BundleFileIndex =
        let reservedFiles = ResizeArray<string>()
        let concepts = ResizeArray<ConceptNodeData>()
        for node in graph.Nodes.Values do
            match node with
            | BundleNode.Concept c -> concepts.Add c
            | BundleNode.Reserved rel when not (String.IsNullOrWhiteSpace rel) -> reservedFiles.Add rel
            | _ -> ()
        buildFileIndexCore Seq.empty reservedFiles concepts

    [<RequireQualifiedAccess>]
    type private TreeHit =
        | Dir of id: FileIndexNodeId * relativePath: string
        | File of id: FileIndexNodeId * relativePath: string * isReserved: bool

    [<RequireQualifiedAccess>]
    type private TreePathResult =
        | External
        | Found of TreeHit
        | Missing

    let private tryNormalizeTreeSegments (baseSegments: string list) (relativeTarget: string) : string list option =
        let mutable stack = List.rev baseSegments
        let mutable escaped = false
        for raw in relativeTarget.Split('/', StringSplitOptions.RemoveEmptyEntries) do
            if not escaped then
                if raw = "." then
                    ()
                elif raw = ".." then
                    match stack with
                    | [] -> escaped <- true
                    | _ :: tail -> stack <- tail
                else
                    stack <- raw :: stack
        if escaped then None
        else Some(List.rev stack)

    let private tryWalkTreeFromDir (startDirId: FileIndexNodeId) (segments: string list) (index: BundleFileIndex) : TreeHit option =
        let rec step (curDirId: FileIndexNodeId) (remaining: string list) =
            match remaining with
            | [] ->
                match Graph.tryFindNode curDirId index with
                | Some(FileIndexNode.Dir(rel, _)) -> Some(TreeHit.Dir(curDirId, rel))
                | _ -> None
            | [ lastSeg ] ->
                let lastNorm = lastSeg.ToLowerInvariant()
                let out = Graph.outBindings curDirId index
                let fileHit =
                    out
                    |> List.tryPick (fun b ->
                        match b.Edge.IndexKind with
                        | FileIndexEdgeKind.ContainsFile seg when seg = lastNorm ->
                            match Graph.tryFindNode b.To index with
                            | Some(FileIndexNode.File(rel, _, isReserved)) -> Some(TreeHit.File(b.To, rel, isReserved))
                            | _ -> None
                        | _ -> None)
                match fileHit with
                | Some hit -> Some hit
                | None ->
                    out
                    |> List.tryPick (fun b ->
                        match b.Edge.IndexKind with
                        | FileIndexEdgeKind.ContainsDir seg when seg = lastNorm ->
                            match Graph.tryFindNode b.To index with
                            | Some(FileIndexNode.Dir(rel, _)) -> Some(TreeHit.Dir(b.To, rel))
                            | _ -> None
                        | _ -> None)
            | seg :: rest ->
                let segNorm = seg.ToLowerInvariant()
                let nextDir =
                    Graph.outBindings curDirId index
                    |> List.tryPick (fun b ->
                        match b.Edge.IndexKind with
                        | FileIndexEdgeKind.ContainsDir s when s = segNorm -> Some b.To
                        | _ -> None)
                match nextDir with
                | Some childDirId -> step childDirId rest
                | None -> None

        step startDirId segments

    let private tryFindConceptViaDefines (fileId: FileIndexNodeId) (index: BundleFileIndex) : ConceptNodeData option =
        Graph.outBindings fileId index
        |> List.tryPick (fun b ->
            if b.Edge.IndexKind = FileIndexEdgeKind.DefinesConcept then
                match Graph.tryFindNode b.To index with
                | Some(FileIndexNode.Concept data) -> Some data
                | _ -> None
            else
                None)

    let private tryFindConceptViaDefaultReadme (dirId: FileIndexNodeId) (index: BundleFileIndex) : ConceptNodeData option =
        Graph.outBindings dirId index
        |> List.tryPick (fun b ->
            if b.Edge.IndexKind = FileIndexEdgeKind.DefaultReadme then
                match Graph.tryFindNode b.To index with
                | Some(FileIndexNode.Concept data) -> Some data
                | _ -> None
            else
                None)

    let private resolveTreePath
        (index: BundleFileIndex)
        (sourceRelPath: string)
        (rawTarget: string)
        (isPathField: bool)
        (allowRootFallback: bool)
        : TreePathResult =
        let trimmed = if isNull rawTarget then "" else rawTarget.Trim()
        if trimmed.Length = 0 then
            TreePathResult.Missing
        elif schemeRegex.IsMatch trimmed || trimmed.StartsWith("//", StringComparison.Ordinal) then
            TreePathResult.External
        else
            let withoutFragment = trimmed.Split('#', 2).[0].Split('?', 2).[0]
            let unescaped =
                try Uri.UnescapeDataString withoutFragment
                with _ -> withoutFragment
            let clean = unescaped.Replace('\\', '/')
            let normSource = sourceRelPath.Replace('\\', '/').TrimStart('/')
            if clean.Length = 0 then
                let srcSegs = normSource.Split('/', StringSplitOptions.RemoveEmptyEntries) |> Array.toList
                match tryWalkTreeFromDir (FileIndexNodeId.Dir "") srcSegs index with
                | Some hit -> TreePathResult.Found hit
                | None -> TreePathResult.Missing
            else
                let fromRoot = clean.StartsWith('/')
                let sourceParts = normSource.Split('/', StringSplitOptions.RemoveEmptyEntries)
                let baseSegs =
                    if fromRoot || sourceParts.Length <= 1 then []
                    else sourceParts.[0 .. sourceParts.Length - 2] |> Array.toList
                let relClean = clean.TrimStart('/')
                match tryNormalizeTreeSegments baseSegs relClean with
                | None -> TreePathResult.External
                | Some segs ->
                    match tryWalkTreeFromDir (FileIndexNodeId.Dir "") segs index with
                    | Some hit -> TreePathResult.Found hit
                    | None when isPathField && allowRootFallback && not fromRoot ->
                        match tryNormalizeTreeSegments [] relClean with
                        | Some fallbackSegs ->
                            match tryWalkTreeFromDir (FileIndexNodeId.Dir "") fallbackSegs index with
                            | Some hit -> TreePathResult.Found hit
                            | None -> TreePathResult.Missing
                        | None -> TreePathResult.External
                    | None -> TreePathResult.Missing

    /// <summary>
    /// Resolve an explicit relative path (exact, <c>.md</c>, or <c>/README.md</c>) against a <see cref="BundleFileIndex"/>.
    /// </summary>
    let tryFindFileInIndex (rawPath: string) (index: BundleFileIndex) : string option =
        if String.IsNullOrWhiteSpace rawPath then
            None
        else
            let norm = rawPath.Trim().Replace('\\', '/').TrimStart('/')
            let tryFile (candidate: string) =
                match Graph.tryFindNode (FileIndexNodeId.File(candidate.ToLowerInvariant())) index with
                | Some(FileIndexNode.File(rel, _, _)) -> Some rel
                | _ -> None
            match tryFile norm with
            | Some rel -> Some rel
            | None when not (norm.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) ->
                match tryFile $"{norm}.md" with
                | Some rel -> Some rel
                | None ->
                    let dirTrimmed = norm.TrimEnd('/')
                    if dirTrimmed.Length > 0 then tryFile $"{dirTrimmed}/README.md"
                    else None
            | None -> None

    let private distinctSortedConcepts (items: seq<ConceptNodeData>) : ConceptNodeData list =
        let seen = HashSet<string>(StringComparer.OrdinalIgnoreCase)
        let list = ResizeArray<ConceptNodeData>()
        for c in items do
            if seen.Add c.Id.Value then
                list.Add c
        list
        |> Seq.sortWith (fun a b -> String.Compare(a.Id.Value, b.Id.Value, StringComparison.Ordinal))
        |> Seq.toList

    let private pickResolution (candidates: ConceptNodeData list) : ConceptRefResolution option =
        match candidates with
        | [] -> None
        | [ single ] -> Some(ConceptRefResolution.Resolved single)
        | many -> Some(ConceptRefResolution.Ambiguous many)

    let private conceptsFromHub (hubId: FileIndexNodeId) (index: BundleFileIndex) : ConceptNodeData list =
        Graph.outBindings hubId index
        |> List.choose (fun b ->
            match Graph.tryFindNode b.To index with
            | Some(FileIndexNode.Concept data) -> Some data
            | _ -> None)
        |> distinctSortedConcepts

    let private resolveSuffixInTree (segments: string array) (index: BundleFileIndex) : ConceptNodeData list =
        if segments.Length < 2 then
            []
        else
            let firstNorm = segments.[0].ToLowerInvariant()
            let startDirs =
                Graph.outBindings (FileIndexNodeId.DirName firstNorm) index
                |> List.choose (fun b ->
                    if b.Edge.IndexKind = FileIndexEdgeKind.HasDirName then Some b.To else None)

            let rec walkDirs (dirs: FileIndexNodeId list) (idx: int) : ConceptNodeData list =
                if List.isEmpty dirs then
                    []
                elif idx = segments.Length - 1 then
                    let lastNorm = segments.[idx].ToLowerInvariant()
                    let matches = ResizeArray<ConceptNodeData>()
                    for dId in dirs do
                        for b in Graph.outBindings dId index do
                            match b.Edge.IndexKind with
                            | FileIndexEdgeKind.ContainsFile seg when seg = lastNorm ->
                                match tryFindConceptViaDefines b.To index with
                                | Some c -> matches.Add c
                                | None -> ()
                            | FileIndexEdgeKind.ContainsFile seg when not (lastNorm.EndsWith(".md", StringComparison.Ordinal)) && seg = $"{lastNorm}.md" ->
                                match tryFindConceptViaDefines b.To index with
                                | Some c -> matches.Add c
                                | None -> ()
                            | FileIndexEdgeKind.ContainsDir seg when seg = lastNorm ->
                                match tryFindConceptViaDefaultReadme b.To index with
                                | Some c -> matches.Add c
                                | None -> ()
                            | _ -> ()
                    distinctSortedConcepts matches
                else
                    let segNorm = segments.[idx].ToLowerInvariant()
                    let nextDirs =
                        dirs
                        |> List.collect (fun dId ->
                            Graph.outBindings dId index
                            |> List.choose (fun b ->
                                match b.Edge.IndexKind with
                                | FileIndexEdgeKind.ContainsDir s when s = segNorm -> Some b.To
                                | _ -> None))
                    walkDirs nextDirs (idx + 1)

            walkDirs startDirs 1

    /// <summary>
    /// Resolve a concept reference (exact ConceptId, recursive tree path suffix, type-key slug, alias, dir README, or unique filename)
    /// against a <see cref="BundleFileIndex"/> graph without silently picking among collisions.
    /// </summary>
    let resolveConceptRef (sourceTypeKey: string option) (rawRef: string) (index: BundleFileIndex) : ConceptRefResolution =
        let trimmed = if isNull rawRef then "" else rawRef.Trim()
        if trimmed.Length = 0 then
            ConceptRefResolution.NotFound
        else
            let clean0 = trimmed.Split('#', 2).[0].Split('?', 2).[0].Trim()
            let clean = clean0.Replace('\\', '/').TrimStart('/')
            if clean.Length = 0 then
                ConceptRefResolution.NotFound
            else
                let cleanNoMd =
                    if clean.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then
                        clean.Substring(0, clean.Length - 3)
                    else
                        clean
                let cleanDir = cleanNoMd.TrimEnd('/')

                // 1. Exact ConceptId (or <dir>/README)
                match Graph.tryFindNode (FileIndexNodeId.Concept(cleanNoMd.ToLowerInvariant())) index with
                | Some(FileIndexNode.Concept exact) -> ConceptRefResolution.Resolved exact
                | _ ->
                    let exactDirReadme =
                        if cleanDir.Length > 0
                           && not (cleanDir.EndsWith("/README", StringComparison.OrdinalIgnoreCase)) then
                            match Graph.tryFindNode (FileIndexNodeId.Concept $"{cleanDir.ToLowerInvariant()}/readme") index with
                            | Some(FileIndexNode.Concept node) -> Some node
                            | _ -> None
                        else
                            None
                    match exactDirReadme with
                    | Some exact -> ConceptRefResolution.Resolved exact
                    | None when cleanDir.Contains('/') ->
                        // 2. Recursive directory-tree suffix traversal (e.g. org/root-proj/README or org/root-proj)
                        let segments = cleanDir.Split('/', StringSplitOptions.RemoveEmptyEntries)
                        let suffixMatches =
                            if segments.Length >= 2 then resolveSuffixInTree segments index else []
                        match pickResolution suffixMatches with
                        | Some res -> res
                        | None -> ConceptRefResolution.NotFound
                    | None ->
                        // 3. Bare identifier: same-type key -> global type-key/alias -> dir README + unique filename
                        let cleanLower = cleanDir.ToLowerInvariant()
                        let sameTypeMatch =
                            match sourceTypeKey with
                            | Some st when not (String.IsNullOrWhiteSpace st) ->
                                conceptsFromHub (FileIndexNodeId.TypeKey(st.Trim().ToLowerInvariant(), cleanLower)) index
                                |> pickResolution
                            | _ -> None
                        match sameTypeMatch with
                        | Some res -> res
                        | None ->
                            match conceptsFromHub (FileIndexNodeId.Identifier cleanLower) index |> pickResolution with
                            | Some res -> res
                            | None ->
                                let dirReadmeMatches =
                                    if clean.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then
                                        []
                                    else
                                        Graph.outBindings (FileIndexNodeId.DirName cleanLower) index
                                        |> List.choose (fun b ->
                                            if b.Edge.IndexKind = FileIndexEdgeKind.HasDirName then
                                                tryFindConceptViaDefaultReadme b.To index
                                            else
                                                None)
                                let fileKey =
                                    if clean.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then clean.ToLowerInvariant()
                                    elif cleanDir.Equals("README", StringComparison.OrdinalIgnoreCase) then "readme.md"
                                    else cleanLower
                                let fileMatches = conceptsFromHub (FileIndexNodeId.FileStem fileKey) index
                                distinctSortedConcepts (dirReadmeMatches @ fileMatches)
                                |> pickResolution
                                |> Option.defaultValue ConceptRefResolution.NotFound

    /// <summary>Resolve a concept reference directly against a built <see cref="OkfBundleGraph"/>.</summary>
    let resolveConceptInGraph
        (sourceTypeKey: string option)
        (rawRef: string)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptRefResolution =
        buildFileIndexFromGraph graph |> resolveConceptRef sourceTypeKey rawRef

    let private conceptNodeForFile (index: BundleFileIndex) (fileId: FileIndexNodeId) (rel: string) (isReserved: bool) : BundleNode =
        if isReserved then
            BundleNode.Reserved rel
        else
            match tryFindConceptViaDefines fileId index with
            | Some data -> BundleNode.Concept data
            | None ->
                let cid = ConceptId.FromRelativePath rel
                BundleNode.Concept
                    { Id = cid
                      Kind = ConceptKind.Custom "Concept"
                      Title = rel
                      Description = None
                      Status = LifecycleStatus.Stable
                      Trust = TrustTier.Unverified
                      Tags = []
                      Atlas = AtlasProfile.Empty
                      Extensions = null }

    let private resolveNodeRef
        (index: BundleFileIndex)
        (sourceRelPath: string)
        (sourceTypeKey: string option)
        (rawTarget: string)
        (isPathField: bool)
        (allowConceptFallback: bool)
        : BundleNode =
        let trimmed = if isNull rawTarget then "" else rawTarget.Trim()
        if trimmed.Length = 0 then
            BundleNode.Missing ""
        else
            match resolveTreePath index sourceRelPath trimmed isPathField true with
            | TreePathResult.External ->
                BundleNode.External trimmed
            | TreePathResult.Found(TreeHit.File(fileId, rel, isReserved)) ->
                if rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then
                    conceptNodeForFile index fileId rel isReserved
                else
                    BundleNode.Reserved rel
            | TreePathResult.Found(TreeHit.Dir(dirId, rel)) ->
                if allowConceptFallback && rel.Length > 0 then
                    match tryFindConceptViaDefaultReadme dirId index with
                    | Some data -> BundleNode.Concept data
                    | None ->
                        let readmeHit =
                            Graph.outBindings dirId index
                            |> List.tryPick (fun b ->
                                match b.Edge.IndexKind with
                                | FileIndexEdgeKind.ContainsFile "readme.md" ->
                                    match Graph.tryFindNode b.To index with
                                    | Some(FileIndexNode.File(rRel, _, isReserved)) -> Some(b.To, rRel, isReserved)
                                    | _ -> None
                                | _ -> None)
                        match readmeHit with
                        | Some(fId, rRel, isReserved) -> conceptNodeForFile index fId rRel isReserved
                        | None -> BundleNode.Reserved rel
                else
                    BundleNode.Reserved rel
            | TreePathResult.Missing when not allowConceptFallback ->
                BundleNode.Missing trimmed
            | TreePathResult.Missing ->
                let clean0 = trimmed.Split('#', 2).[0].Split('?', 2).[0].Trim()
                let pathCandidateMatched =
                    if clean0.Length > 0 && not (clean0.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) then
                        match resolveTreePath index sourceRelPath $"{clean0}.md" true true with
                        | TreePathResult.Found(TreeHit.File(fileId, rel, isReserved)) ->
                            Some(conceptNodeForFile index fileId rel isReserved)
                        | _ ->
                            let dirTrimmed = clean0.Replace('\\', '/').TrimEnd('/')
                            if dirTrimmed.Length > 0 then
                                match resolveTreePath index sourceRelPath $"{dirTrimmed}/README.md" true true with
                                | TreePathResult.Found(TreeHit.File(fileId, rel, isReserved)) ->
                                    Some(conceptNodeForFile index fileId rel isReserved)
                                | _ -> None
                            else
                                None
                    else
                        None

                match pathCandidateMatched with
                | Some node -> node
                | None ->
                    match resolveConceptRef sourceTypeKey trimmed index with
                    | ConceptRefResolution.Resolved data -> BundleNode.Concept data
                    | ConceptRefResolution.Ambiguous _
                    | ConceptRefResolution.NotFound -> BundleNode.Missing trimmed

    /// <summary>
    /// Parse and prepare a single <see cref="BundleFile"/> into a bundle-independent <see cref="PreparedConcept"/>.
    /// Returns <c>None</c> for reserved files (<c>index.md</c>, <c>log.md</c>), non-concepts, or parse failures.
    /// </summary>
    let tryPrepareConcept (reader: IConceptFormatReader) (file: BundleFile) : PreparedConcept option =
        let rel = file.RelativePath.Replace('\\', '/').TrimStart('/')
        let slash = rel.LastIndexOf('/')
        let fileName = if slash >= 0 then rel.Substring(slash + 1) else rel
        if String.Equals(fileName, "index.md", StringComparison.Ordinal)
           || String.Equals(fileName, "log.md", StringComparison.Ordinal) then
            None
        else
            try
                let id = ConceptId.FromRelativePath rel
                let doc = reader.Read(file.Content, id)
                let fm = doc.Frontmatter
                if doc.IsConcept && not (isNull fm) then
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
                    let typeKey = (if isNull fm.Type then "" else fm.Type).Trim().ToLowerInvariant()
                    let extEntries =
                        if isNull fm.Extensions then []
                        else
                            [ for kv in fm.Extensions do
                                  yield! collectExtensionStrings (kv.Key.Trim().ToLowerInvariant()) kv.Value ]
                    let parentRef = tryExtractScalarExtension fm.Extensions "parent"
                    Some
                        { RelativePath = rel
                          TypeKey = typeKey
                          Data = data
                          Links = doc.ExtractLinks()
                          ExtEntries = extEntries
                          ParentRef = parentRef }
                else
                    None
            with _ -> None

    /// <summary>
    /// Assemble an indexed directed multigraph and its recursive <see cref="BundleFileIndex"/>
    /// from pre-parsed <see cref="PreparedConcept"/> items and a <see cref="BundleContent"/>.
    /// </summary>
    let buildFromPreparedWithIndex (bundle: BundleContent) (prepared: seq<PreparedConcept>) : BuiltBundleGraph =
        let preparedList = Seq.toList prepared
        let conceptNodes = preparedList |> List.map (fun p -> BundleNode.Concept p.Data)
        let fileIndex = buildFileIndex bundle preparedList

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
            preparedList
            |> List.collect (fun p ->
                let rel = p.RelativePath
                let data = p.Data
                let id = data.Id
                let fromId = BundleNodeId.Concept id.Value
                let links = p.Links
                let atlas = data.Atlas
                let conceptKind = data.Kind |> normKind
                let sourceTypeOpt = if p.TypeKey.Length > 0 then Some p.TypeKey else None

                let linkEdges =
                    links.Targets
                    |> Seq.map (fun target ->
                        let isPathField = target.Origin = ConceptLinkOrigin.PathField
                        let allowConceptFallback =
                            isPathField && String.Equals(target.FieldName, "superseded_by", StringComparison.OrdinalIgnoreCase)
                        let targetNode =
                            resolveNodeRef
                                fileIndex
                                rel
                                (if allowConceptFallback then sourceTypeOpt else None)
                                target.Target
                                isPathField
                                allowConceptFallback
                        let toId = nodeIdOf targetNode
                        let edge =
                            { Kind = classifyEdgeKind target
                              FieldName = Option.ofObj target.FieldName
                              Line = Option.ofNullable target.Line1Based
                              RawTarget = target.Target }
                        targetNode, { From = fromId; To = toId; Edge = edge })
                    |> Seq.toList

                let extEntries = p.ExtEntries

                let extLinkEdges =
                    extEntries
                    |> List.choose (fun (keyPath, valStr) ->
                        let rootKey = keyPath.Split('.').[0]
                        if Set.contains rootKey skippedExtensionLinkPrefixes then
                            None
                        elif Set.contains rootKey externalArtifactFields then
                            let targetNode =
                                match resolveTreePath fileIndex rel valStr true true with
                                | TreePathResult.Found(TreeHit.File(fileId, foundRel, isReserved)) ->
                                    if foundRel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) then
                                        conceptNodeForFile fileIndex fileId foundRel isReserved
                                    else
                                        BundleNode.Reserved foundRel
                                | _ -> BundleNode.External valStr
                            let edge =
                                { Kind = BundleEdgeKind.Relation rootKey
                                  FieldName = Some keyPath
                                  Line = None
                                  RawTarget = valStr }
                            Some(targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })
                        elif Set.contains rootKey semanticConceptRefFields then
                            let targetNode = resolveNodeRef fileIndex rel sourceTypeOpt valStr true true
                            let edge =
                                { Kind = BundleEdgeKind.Relation rootKey
                                  FieldName = Some keyPath
                                  Line = None
                                  RawTarget = valStr }
                            Some(targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })
                        elif rootKey = "links" then
                            match resolveNodeRef fileIndex rel sourceTypeOpt valStr true true with
                            | (BundleNode.Concept _ | BundleNode.External _) as targetNode ->
                                let edge =
                                    { Kind = BundleEdgeKind.MarkdownLink
                                      FieldName = Some keyPath
                                      Line = None
                                      RawTarget = valStr }
                                Some(targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })
                            | _ -> None
                        elif isReferenceLikeTarget valStr then
                            let targetNode = resolveNodeRef fileIndex rel None valStr true false
                            let relKind =
                                if keyPath = "sections.nodes" then BundleEdgeKind.Relation "nodes"
                                else BundleEdgeKind.Relation keyPath
                            let edge =
                                { Kind = relKind
                                  FieldName = Some keyPath
                                  Line = None
                                  RawTarget = valStr }
                            Some(targetNode, { From = fromId; To = nodeIdOf targetNode; Edge = edge })
                        else
                            None)

                let parentEdges =
                    match p.ParentRef with
                    | Some parentVal ->
                        let targetNode = resolveNodeRef fileIndex rel sourceTypeOpt parentVal true true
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
                        let targetNode = resolveNodeRef fileIndex rel sourceTypeOpt rawTarget true true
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
                        let targetNode = resolveNodeRef fileIndex rel sourceTypeOpt rawTarget true true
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
                        let targetNode = resolveNodeRef fileIndex rel None rawTarget true false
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

        { Graph = Graph.ofBindings nodeIdOf mergedNodes bindings
          FileIndex = fileIndex }

    /// <summary>
    /// Assemble an indexed directed multigraph from pre-parsed <see cref="PreparedConcept"/> items
    /// and a <see cref="BundleContent"/> path index (zero file parsing, supports incremental rebuilds).
    /// </summary>
    let buildFromPrepared (bundle: BundleContent) (prepared: seq<PreparedConcept>) : Graph<BundleNodeId, BundleNode, BundleEdge> =
        (buildFromPreparedWithIndex bundle prepared).Graph

    /// <summary>
    /// Build an indexed directed multigraph from an in-memory <see cref="BundleContent"/>
    /// and an <see cref="IConceptFormatReader"/> (zero filesystem IO).
    /// </summary>
    let build (reader: IConceptFormatReader) (bundle: BundleContent) : Graph<BundleNodeId, BundleNode, BundleEdge> =
        let files = bundle.Files
        let prepared = Array.zeroCreate<PreparedConcept option> files.Count
        if files.Count > 16 then
            Parallel.For(0, files.Count, fun i ->
                prepared.[i] <- tryPrepareConcept reader files.[i])
            |> ignore
        else
            for i = 0 to files.Count - 1 do
                prepared.[i] <- tryPrepareConcept reader files.[i]

        prepared
        |> Array.choose id
        |> buildFromPrepared bundle

    /// <summary>Validate structural graph invariants using declarative <see cref="BundleProfileRules"/>.</summary>
    let validateWithRules
        (rules: BundleProfileRules)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : GraphValidationResult<BundleNodeId, BundleEdge> =
        let isLifecycleCycleEdge (b: EdgeBinding<BundleNodeId, BundleEdge>) =
            match b.Edge.Kind with
            | BundleEdgeKind.SupersededBy
            | BundleEdgeKind.Supersedes
            | BundleEdgeKind.DependsOn
            | BundleEdgeKind.Parent -> true
            | _ -> false

        let checkContourBoundary (_kind: BundleEdgeKind) (binding: EdgeBinding<BundleNodeId, BundleEdge>) (fromSort: BundleNodeSort) (toSort: BundleNodeSort) =
            if not rules.EnableAtlasContourCheck then
                Ok()
            else
                match fromSort, toSort with
                | BundleNodeSort.PublicConcept, BundleNodeSort.PersonalConcept ->
                    Error $"Public concept '{binding.From.AsDisplayString}' references personal concept '{binding.To.AsDisplayString}'."
                | _ -> Ok()

        let sortFieldKey =
            if String.IsNullOrWhiteSpace rules.SortField then "sort"
            else rules.SortField.Trim()

        let extractSortOpt (_id: BundleNodeId) (nodeOpt: BundleNode option) : string option =
            match nodeOpt with
            | Some(BundleNode.Concept c) -> tryExtractScalarExtension c.Extensions sortFieldKey
            | _ -> None

        let checkSortPurity (kind: BundleEdgeKind) (binding: EdgeBinding<BundleNodeId, BundleEdge>) (fromSort: string) (toSort: string) =
            match kind with
            | BundleEdgeKind.DependsOn ->
                let violated =
                    rules.SortPurityGuards
                    |> List.tryFind (fun g ->
                        String.Equals(fromSort, g.SourceSort, StringComparison.Ordinal)
                        && g.ForbiddenDependencySorts.Contains toSort)
                match violated with
                | Some _ ->
                    Error $"Sort purity violation: '{binding.From.AsDisplayString}' (sort: {fromSort}) cannot depend on '{binding.To.AsDisplayString}' (sort: {toSort})."
                | None -> Ok()
            | _ -> Ok()

        let checks =
            [ yield GraphValidation.requireClosedEndpoints "OKFG001"
              yield GraphValidation.forbidCycles "OKFG002" isLifecycleCycleEdge
              if rules.EnableAtlasContourCheck then
                  yield
                      GraphValidation.validateEdgeSortsWith
                          "OKFG003"
                          (fun _ nodeOpt -> nodeOpt |> Option.map sortOf)
                          (fun e -> e.Kind)
                          checkContourBoundary
              if not (List.isEmpty rules.SortPurityGuards) then
                  yield
                      GraphValidation.validateEdgeSortsWith
                          "OKFG004"
                          extractSortOpt
                          (fun e -> e.Kind)
                          checkSortPurity ]

        GraphValidation.validateAll checks graph

    /// <summary>Validate structural graph invariants: closed endpoints, no lifecycle/dependency cycles, and contour isolation.</summary>
    let validate (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) : GraphValidationResult<BundleNodeId, BundleEdge> =
        validateWithRules BundleProfileRules.Default graph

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

    /// <summary>
    /// Compute the transitive DAG dependency closure (prerequisites first in topological post-order when <c>reverse = false</c>,
    /// or downstream dependents when <c>reverse = true</c>) along the specified edge kinds
    /// (defaults to <c>DependsOn</c>, <c>Parent</c>, and <c>Relation "nodes"</c> when <paramref name="edgeKinds"/> is empty).
    /// </summary>
    let dependencyClosure
        (reverse: bool)
        (edgeKinds: seq<BundleEdgeKind>)
        (seedId: ConceptId)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptNodeData list =
        let allowedKinds =
            let explicit = Set.ofSeq edgeKinds
            if Set.isEmpty explicit then
                Set.ofList [ BundleEdgeKind.DependsOn; BundleEdgeKind.Parent; BundleEdgeKind.Relation "nodes" ]
            else
                explicit

        let visited = HashSet<BundleNodeId>()
        let ordered = ResizeArray<ConceptNodeData>()

        let rec dfs (curId: BundleNodeId) =
            if visited.Add curId then
                let neighbors =
                    if not reverse then
                        Graph.outBindings curId graph
                        |> Seq.filter (fun b -> allowedKinds.Contains b.Edge.Kind)
                        |> Seq.map (fun b -> b.To)
                    else
                        Graph.inBindings curId graph
                        |> Seq.filter (fun b -> allowedKinds.Contains b.Edge.Kind)
                        |> Seq.map (fun b -> b.From)
                for nextId in neighbors do
                    dfs nextId
                match Graph.tryFindNode curId graph with
                | Some(BundleNode.Concept c) -> ordered.Add c
                | _ -> ()

        dfs (BundleNodeId.Concept seedId.Value)
        if reverse then
            // For dependents: reverse post-order puts the seed first, followed by direct then transitive dependents.
            let arr = ordered.ToArray()
            Array.Reverse arr
            Array.toList arr
        else
            Seq.toList ordered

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

    let private containsTokenWord (haystack: string) (needle: string) : bool =
        if String.IsNullOrEmpty haystack || String.IsNullOrEmpty needle then
            false
        else
            let mutable idx = haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase)
            let mutable found = false
            while idx >= 0 && not found do
                let beforeOk = idx = 0 || not (Char.IsLetterOrDigit haystack.[idx - 1])
                let afterPos = idx + needle.Length
                let afterOk = afterPos >= haystack.Length || not (Char.IsLetterOrDigit haystack.[afterPos])
                if beforeOk && afterOk then
                    found <- true
                else
                    idx <- haystack.IndexOf(needle, idx + 1, StringComparison.OrdinalIgnoreCase)
            found

    let private statusRank (status: LifecycleStatus) : int =
        match status with
        | LifecycleStatus.Stable -> 0
        | LifecycleStatus.Draft -> 1
        | LifecycleStatus.Unknown -> 2
        | LifecycleStatus.Deprecated -> 3
        | _ -> 2

    let private rankKeyForQuery
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        (q: string)
        (tokens: string array)
        (c: ConceptNodeData) =
        let id = c.Id.Value
        let title = c.Title
        let desc = c.Description |> Option.defaultValue ""
        let tags = c.Tags
        let project = c.Atlas.Project |> Option.defaultValue ""
        let domain = c.Atlas.Domain |> Option.defaultValue ""
        let world = c.Atlas.World |> Option.map (fun w -> w.DottedId) |> Option.defaultValue ""
        let scope = c.Atlas.Scope |> Option.map (fun s -> s.Value) |> Option.defaultValue ""

        let tokenMatchesAny (tok: string) =
            id.Contains(tok, StringComparison.OrdinalIgnoreCase)
            || title.Contains(tok, StringComparison.OrdinalIgnoreCase)
            || desc.Contains(tok, StringComparison.OrdinalIgnoreCase)
            || (tags |> List.exists (fun t -> t.Contains(tok, StringComparison.OrdinalIgnoreCase)))
            || project.Contains(tok, StringComparison.OrdinalIgnoreCase)
            || domain.Contains(tok, StringComparison.OrdinalIgnoreCase)
            || world.Contains(tok, StringComparison.OrdinalIgnoreCase)
            || scope.Contains(tok, StringComparison.OrdinalIgnoreCase)

        if not (tokens |> Array.forall tokenMatchesAny) then
            None
        else
            let idSegments = id.Split('/')
            let lastSeg = if idSegments.Length > 0 then idSegments.[idSegments.Length - 1] else id
            let parentSeg =
                if idSegments.Length >= 2 && lastSeg.Equals("README", StringComparison.OrdinalIgnoreCase) then
                    idSegments.[idSegments.Length - 2]
                else
                    ""

            let isDeprecated = c.Status = LifecycleStatus.Deprecated
            let isArchived =
                tryExtractScalarExtension c.Extensions "state"
                |> Option.exists (fun s -> s.Equals("archived", StringComparison.OrdinalIgnoreCase))

            let exactIdentity =
                project.Equals(q, StringComparison.OrdinalIgnoreCase)
                || id.Equals(q, StringComparison.OrdinalIgnoreCase)
                || lastSeg.Equals(q, StringComparison.OrdinalIgnoreCase)
                || parentSeg.Equals(q, StringComparison.OrdinalIgnoreCase)

            let exactTitleOrTag =
                title.Equals(q, StringComparison.OrdinalIgnoreCase)
                || (tags |> List.exists (fun t -> t.Equals(q, StringComparison.OrdinalIgnoreCase)))

            let phraseWordTitleOrId =
                containsTokenWord title q || containsTokenWord id q

            let allTokensInTitleOrId =
                (idSegments |> Array.exists (fun s -> s.Equals(q, StringComparison.OrdinalIgnoreCase)))
                || (tokens |> Array.forall (fun tok ->
                    title.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || id.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || project.Contains(tok, StringComparison.OrdinalIgnoreCase)))

            let matchesNonDescMetadata =
                tokens |> Array.forall (fun tok ->
                    id.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || title.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || (tags |> List.exists (fun t -> t.Contains(tok, StringComparison.OrdinalIgnoreCase)))
                    || project.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || domain.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || world.Contains(tok, StringComparison.OrdinalIgnoreCase)
                    || scope.Contains(tok, StringComparison.OrdinalIgnoreCase))

            let matchTier =
                if exactIdentity then 0
                elif exactTitleOrTag then 1
                elif phraseWordTitleOrId then 2
                elif allTokensInTitleOrId then 3
                elif matchesNonDescMetadata then 4
                else 5

            let titleWordHits =
                tokens |> Array.filter (fun tok -> containsTokenWord title tok) |> Array.length
            let titleContainsHits =
                tokens |> Array.filter (fun tok -> title.Contains(tok, StringComparison.OrdinalIgnoreCase)) |> Array.length
            let idWordHits =
                tokens |> Array.filter (fun tok -> containsTokenWord id tok) |> Array.length
            let notIsReadme = not (lastSeg.Equals("README", StringComparison.OrdinalIgnoreCase))

            let nid = BundleNodeId.Concept id
            let inDeg =
                Graph.inBindings nid graph
                |> Seq.filter (fun b -> not (BundleEdgeKind.isFacetEdge b.Edge.Kind))
                |> Seq.length
            let outDeg =
                Graph.outBindings nid graph
                |> Seq.filter (fun b -> not (BundleEdgeKind.isFacetEdge b.Edge.Kind))
                |> Seq.length

            Some(
                isDeprecated,
                isArchived,
                matchTier,
                -titleWordHits,
                -titleContainsHits,
                -idWordHits,
                notIsReadme,
                statusRank c.Status,
                -inDeg,
                -outDeg,
                id)

    let private tryMapFieldToFacet (key: string) (rawValue: string) : GraphFacet option =
        let k = key.Trim().ToLowerInvariant()
        let v = rawValue.Trim()
        if k.Length = 0 || v.Length = 0 then
            None
        else
            match k with
            | "type" | "kind" ->
                ConceptKind.parse v |> Option.map GraphFacet.Kind
            | "status" ->
                match Enum.TryParse<LifecycleStatus>(v, ignoreCase = true) with
                | true, st -> Some(GraphFacet.Status st)
                | false, _ -> None
            | "trust" ->
                let normTrust = v.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal)
                match Enum.TryParse<TrustTier>(normTrust, ignoreCase = true) with
                | true, tr -> Some(GraphFacet.Trust tr)
                | false, _ -> None
            | "contour" ->
                Contour.parse v |> Option.map GraphFacet.Contour
            | "layer" ->
                MemoryLayer.parse v |> Option.map GraphFacet.Layer
            | "domain" ->
                Some(GraphFacet.Domain(v.ToLowerInvariant()))
            | "world" ->
                WorldRef.parse v |> Option.map GraphFacet.World
            | "scope" ->
                Some(GraphFacet.Scope(ScopeId(v.ToLowerInvariant())))
            | "project" ->
                Some(GraphFacet.Project(v.ToLowerInvariant()))
            | "epistemic" ->
                EpistemicBasis.parse v |> Option.map GraphFacet.Epistemic
            | "id" | "path" | "title" | "description" | "tag" | "tags" ->
                None
            | _ when not (k.Contains('.')) && v.Length <= 128 ->
                Some(GraphFacet.Field(k, v.ToLowerInvariant()))
            | _ ->
                None

    let private conceptFieldValues (key: string) (c: ConceptNodeData) : string list =
        let k = key.Trim().ToLowerInvariant()
        match k with
        | "id" -> [ c.Id.Value ]
        | "path" -> [ c.Id.ToRelativeFilePath() ]
        | "type" | "kind" -> [ c.Kind.WireValue ]
        | "title" -> [ c.Title ]
        | "description" -> Option.toList c.Description
        | "status" -> [ c.Status.ToString().ToLowerInvariant() ]
        | "trust" -> [ c.Trust.ToString() ]
        | "contour" -> c.Atlas.Contour |> Option.map (fun x -> x.WireValue) |> Option.toList
        | "domain" -> Option.toList c.Atlas.Domain
        | "world" ->
            match c.Atlas.World with
            | Some w -> [ w.DottedId; w.World ] |> List.distinct
            | None -> []
        | "layer" -> c.Atlas.Layer |> Option.map (fun x -> x.WireValue) |> Option.toList
        | "scope" -> c.Atlas.Scope |> Option.map (fun x -> x.Value) |> Option.toList
        | "project" -> Option.toList c.Atlas.Project
        | "epistemic" -> c.Atlas.Epistemic |> Option.map (fun x -> x.Basis.WireValue) |> Option.toList
        | "tag" | "tags" -> c.Tags
        | _ ->
            if isNull c.Extensions then
                []
            else
                c.Extensions
                |> Seq.collect (fun kv -> collectExtensionStrings (kv.Key.Trim().ToLowerInvariant()) kv.Value)
                |> Seq.filter (fun (entryKey, _) -> entryKey.Equals(k, StringComparison.OrdinalIgnoreCase))
                |> Seq.map snd
                |> Seq.toList

    let private conceptFieldExists (key: string) (c: ConceptNodeData) : bool =
        let k = key.Trim().ToLowerInvariant()
        match k with
        | "id" | "path" | "type" | "kind" | "title" -> true
        | "status" -> c.Status <> LifecycleStatus.Unknown
        | "trust" -> c.Trust <> TrustTier.Unverified
        | "description" -> c.Description.IsSome
        | "contour" -> c.Atlas.Contour.IsSome
        | "domain" -> c.Atlas.Domain.IsSome
        | "world" -> c.Atlas.World.IsSome
        | "layer" -> c.Atlas.Layer.IsSome
        | "scope" -> c.Atlas.Scope.IsSome
        | "project" -> c.Atlas.Project.IsSome
        | "epistemic" -> c.Atlas.Epistemic.IsSome
        | "tag" | "tags" -> not (List.isEmpty c.Tags)
        | _ ->
            if isNull c.Extensions then
                false
            else
                let prefix = k + "."
                c.Extensions
                |> Seq.collect (fun kv -> collectExtensionStrings (kv.Key.Trim().ToLowerInvariant()) kv.Value)
                |> Seq.exists (fun (entryKey, _) ->
                    entryKey.Equals(k, StringComparison.OrdinalIgnoreCase)
                    || entryKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))

    let private evaluateConceptFilter
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        (lazyIndex: Lazy<BundleFileIndex>)
        (allConceptIds: Lazy<Set<BundleNodeId>>)
        (filter: ConceptFilter)
        : Set<BundleNodeId> =
        let tryConcept (id: BundleNodeId) =
            match Graph.tryFindNode id graph with
            | Some(BundleNode.Concept c) -> Some c
            | _ -> None

        let rec eval (f: ConceptFilter) : Set<BundleNodeId> =
            match f with
            | ConceptFilter.MatchAll ->
                allConceptIds.Value
            | ConceptFilter.MatchNone ->
                Set.empty
            | ConceptFilter.Facet facet ->
                Graph.inNeighbors (BundleNodeId.Facet(normalizeFacet facet)) graph
                |> Set.ofList
            | ConceptFilter.Tag tagVal ->
                let want = tagVal.Trim()
                if want.Length = 0 then
                    Set.empty
                else
                    allConceptIds.Value
                    |> Set.filter (fun id ->
                        match tryConcept id with
                        | Some c -> c.Tags |> List.exists (fun t -> t.Equals(want, StringComparison.OrdinalIgnoreCase))
                        | None -> false)
            | ConceptFilter.Subdir dirRaw ->
                let dir = dirRaw.Trim().Replace('\\', '/').Trim('/')
                if dir.Length = 0 || dir = "." then
                    allConceptIds.Value
                else
                    allConceptIds.Value
                    |> Set.filter (fun id ->
                        match tryConcept id with
                        | Some c ->
                            c.Id.Value.Equals(dir, StringComparison.OrdinalIgnoreCase)
                            || c.Id.Value.StartsWith($"{dir}/", StringComparison.OrdinalIgnoreCase)
                        | None -> false)
            | ConceptFilter.ConnectedTo(targetId, edgeKindOpt) ->
                let resolvedTargetId =
                    match targetId with
                    | BundleNodeId.Concept raw when Option.isNone (Graph.tryFindNode targetId graph) ->
                        match resolveConceptRef None raw lazyIndex.Value with
                        | ConceptRefResolution.Resolved c -> BundleNodeId.Concept c.Id.Value
                        | _ -> targetId
                    | _ -> targetId
                let matchingOut =
                    Graph.outBindings resolvedTargetId graph
                    |> Seq.filter (fun b ->
                        not (BundleEdgeKind.isFacetEdge b.Edge.Kind)
                        && (match edgeKindOpt with Some ek -> b.Edge.Kind = ek | None -> true))
                    |> Seq.map (fun b -> b.To)
                let matchingIn =
                    Graph.inBindings resolvedTargetId graph
                    |> Seq.filter (fun b ->
                        not (BundleEdgeKind.isFacetEdge b.Edge.Kind)
                        && (match edgeKindOpt with Some ek -> b.Edge.Kind = ek | None -> true))
                    |> Seq.map (fun b -> b.From)
                Seq.append matchingOut matchingIn
                |> Seq.filter (fun id -> tryConcept id |> Option.isSome)
                |> Set.ofSeq
            | ConceptFilter.OutgoingTo(targetId, edgeKindOpt) ->
                let resolvedTargetId =
                    match targetId with
                    | BundleNodeId.Concept raw when Option.isNone (Graph.tryFindNode targetId graph) ->
                        match resolveConceptRef None raw lazyIndex.Value with
                        | ConceptRefResolution.Resolved c -> BundleNodeId.Concept c.Id.Value
                        | _ -> targetId
                    | _ -> targetId
                Graph.inBindings resolvedTargetId graph
                |> Seq.filter (fun b ->
                    not (BundleEdgeKind.isFacetEdge b.Edge.Kind)
                    && (match edgeKindOpt with Some ek -> b.Edge.Kind = ek | None -> true))
                |> Seq.map (fun b -> b.From)
                |> Seq.filter (fun id -> tryConcept id |> Option.isSome)
                |> Set.ofSeq
            | ConceptFilter.IncomingFrom(sourceId, edgeKindOpt) ->
                let resolvedSourceId =
                    match sourceId with
                    | BundleNodeId.Concept raw when Option.isNone (Graph.tryFindNode sourceId graph) ->
                        match resolveConceptRef None raw lazyIndex.Value with
                        | ConceptRefResolution.Resolved c -> BundleNodeId.Concept c.Id.Value
                        | _ -> sourceId
                    | _ -> sourceId
                Graph.outBindings resolvedSourceId graph
                |> Seq.filter (fun b ->
                    not (BundleEdgeKind.isFacetEdge b.Edge.Kind)
                    && (match edgeKindOpt with Some ek -> b.Edge.Kind = ek | None -> true))
                |> Seq.map (fun b -> b.To)
                |> Seq.filter (fun id -> tryConcept id |> Option.isSome)
                |> Set.ofSeq
            | ConceptFilter.EdgeKind ek ->
                graph.Bindings
                |> Seq.filter (fun b -> b.Edge.Kind = ek)
                |> Seq.collect (fun b -> [ b.From; b.To ])
                |> Seq.filter (fun id -> tryConcept id |> Option.isSome)
                |> Set.ofSeq
            | ConceptFilter.HasOutgoing ek ->
                graph.Bindings
                |> Seq.filter (fun b -> b.Edge.Kind = ek)
                |> Seq.map (fun b -> b.From)
                |> Seq.filter (fun id -> tryConcept id |> Option.isSome)
                |> Set.ofSeq
            | ConceptFilter.HasIncoming ek ->
                graph.Bindings
                |> Seq.filter (fun b -> b.Edge.Kind = ek)
                |> Seq.map (fun b -> b.To)
                |> Seq.filter (fun id -> tryConcept id |> Option.isSome)
                |> Set.ofSeq
            | ConceptFilter.Field(key, op, values) ->
                let cleanValues =
                    values
                    |> List.map (fun v -> if isNull v then "" else v.Trim())
                    |> List.filter (fun v -> v.Length > 0)

                let evalOneEq (v: string) : Set<BundleNodeId> =
                    match tryMapFieldToFacet key v with
                    | Some facet ->
                        Graph.inNeighbors (BundleNodeId.Facet(normalizeFacet facet)) graph
                        |> Set.ofList
                    | None ->
                        allConceptIds.Value
                        |> Set.filter (fun id ->
                            match tryConcept id with
                            | Some c ->
                                conceptFieldValues key c
                                |> List.exists (fun fv -> fv.Equals(v, StringComparison.OrdinalIgnoreCase))
                            | None -> false)

                match op with
                | ConceptFieldOp.Eq ->
                    match cleanValues with
                    | [] -> Set.empty
                    | [ single ] -> evalOneEq single
                    | many ->
                        many
                        |> List.map evalOneEq
                        |> List.reduce Set.union
                | ConceptFieldOp.In ->
                    match cleanValues with
                    | [] -> Set.empty
                    | many ->
                        many
                        |> List.map evalOneEq
                        |> List.reduce Set.union
                | ConceptFieldOp.Neq ->
                    match cleanValues with
                    | [] -> allConceptIds.Value
                    | [ single ] -> Set.difference allConceptIds.Value (evalOneEq single)
                    | many ->
                        let excluded = many |> List.map evalOneEq |> List.reduce Set.union
                        Set.difference allConceptIds.Value excluded
                | ConceptFieldOp.Contains ->
                    match cleanValues with
                    | [] -> Set.empty
                    | needles ->
                        allConceptIds.Value
                        |> Set.filter (fun id ->
                            match tryConcept id with
                            | Some c ->
                                let fieldVals = conceptFieldValues key c
                                needles
                                |> List.exists (fun needle ->
                                    fieldVals
                                    |> List.exists (fun fv -> fv.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                            | None -> false)
                | ConceptFieldOp.Exists ->
                    allConceptIds.Value
                    |> Set.filter (fun id ->
                        match tryConcept id with
                        | Some c -> conceptFieldExists key c
                        | None -> false)
            | ConceptFilter.And filters ->
                match filters with
                | [] -> allConceptIds.Value
                | first :: rest ->
                    let mutable acc = eval first
                    for next in rest do
                        if not (Set.isEmpty acc) then
                            acc <- Set.intersect acc (eval next)
                    acc
            | ConceptFilter.Or filters ->
                match filters with
                | [] -> Set.empty
                | many ->
                    many
                    |> List.map eval
                    |> List.reduce Set.union
            | ConceptFilter.Not inner ->
                Set.difference allConceptIds.Value (eval inner)

        eval filter

    let private filterConceptsCore
        (lazyIndex: Lazy<BundleFileIndex>)
        (filter: ConceptFilter)
        (textQuery: string option)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptNodeData list =
        let allConceptIds =
            lazy
                (graph.Nodes
                 |> Seq.choose (fun kv ->
                     match kv.Value with
                     | BundleNode.Concept _ -> Some kv.Key
                     | _ -> None)
                 |> Set.ofSeq)

        let matchedIds = evaluateConceptFilter graph lazyIndex allConceptIds filter

        let concepts =
            matchedIds
            |> Seq.choose (fun id ->
                match Graph.tryFindNode id graph with
                | Some(BundleNode.Concept c) -> Some c
                | _ -> None)

        let textWant =
            textQuery
            |> Option.map (fun s -> s.Trim())
            |> Option.filter (fun s -> s.Length > 0)

        match textWant with
        | None ->
            concepts
            |> Seq.sortBy (fun c -> c.Status, c.Id.Value)
            |> Seq.toList
        | Some q ->
            let tokens = q.Split([| ' '; '\t'; '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            concepts
            |> Seq.choose (fun c ->
                rankKeyForQuery graph q tokens c
                |> Option.map (fun rank -> rank, c))
            |> Seq.sortBy fst
            |> Seq.map snd
            |> Seq.toList

    /// <summary>
    /// Filter concept nodes using a recursive boolean <see cref="ConceptFilter"/> expression
    /// over facets, arbitrary YAML fields, tags, and graph edges, reusing a prebuilt <see cref="BundleFileIndex"/>.
    /// </summary>
    let filterConceptsWithIndex
        (fileIndex: BundleFileIndex)
        (filter: ConceptFilter)
        (textQuery: string option)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptNodeData list =
        filterConceptsCore (lazy fileIndex) filter textQuery graph

    /// <summary>
    /// Filter concept nodes using a recursive boolean <see cref="ConceptFilter"/> expression
    /// over facets, arbitrary YAML fields, tags, and graph edges, with optional text search ranking.
    /// </summary>
    let filterConcepts
        (filter: ConceptFilter)
        (textQuery: string option)
        (graph: Graph<BundleNodeId, BundleNode, BundleEdge>)
        : ConceptNodeData list =
        filterConceptsCore (lazy (buildFileIndexFromGraph graph)) filter textQuery graph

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
        let facetFilters = facets |> List.map ConceptFilter.Facet
        let edgeFilters =
            match connectedTo, edgeKind with
            | Some targetId, ekOpt -> [ ConceptFilter.ConnectedTo(targetId, ekOpt) ]
            | None, Some ek -> [ ConceptFilter.EdgeKind ek ]
            | None, None -> []
        let subdirFilters =
            match subdir with
            | Some s when not (String.IsNullOrWhiteSpace s) -> [ ConceptFilter.Subdir s ]
            | _ -> []
        let combined =
            match facetFilters @ edgeFilters @ subdirFilters with
            | [] -> ConceptFilter.MatchAll
            | list -> ConceptFilter.And list
        filterConcepts combined textQuery graph

    /// <summary>Render a subgraph or full bundle graph to deterministic Mermaid syntax.</summary>
    let toMermaid (graph: Graph<BundleNodeId, BundleNode, BundleEdge>) : string =
        let labelFn (id: BundleNodeId) (node: BundleNode) =
            match node with
            | BundleNode.Concept data -> $"{data.Id.Value}\\n[{data.Kind.WireValue}]"
            | _ -> id.AsDisplayString

        let opts =
            { GraphProjection.defaultMermaidOptions labelFn with
                EdgeLabel = Some(fun b -> Some b.Edge.Kind.WireName) }
        GraphProjection.toMermaid opts graph
