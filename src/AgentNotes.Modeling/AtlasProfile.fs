namespace AgentNotes.Modeling

open System
open System.Collections
open System.Collections.Generic
open OpenKnowledgeFormat

/// <summary>
/// Serialization-facing OKF profile DTO for <c>Frontmatter.GetExtension&lt;AtlasProfileDto&gt;()</c>
/// and <c>KnowledgeProfile.FromType&lt;AtlasProfileDto&gt;()</c> (ADR 026 §3, ADR 028 §2.3).
/// Kept tolerant at the YAML boundary; parsed into strict algebraic types in <see cref="AtlasProfile"/>.
/// </summary>
[<AllowNullLiteral>]
type AtlasProfileDto() =
    member val Project: string | null = null with get, set
    member val Subproject: string | null = null with get, set
    member val Aliases: obj | null = null with get, set
    member val Scope: string | null = null with get, set
    member val Contour: string | null = null with get, set
    member val Layer: string | null = null with get, set
    member val World: string | null = null with get, set
    member val Subworld: string | null = null with get, set
    member val RelatedWorlds: obj | null = null with get, set
    member val Domain: string | null = null with get, set
    member val Dod: obj | null = null with get, set
    member val Idea: obj | null = null with get, set
    member val Language: string | null = null with get, set
    member val Epistemic: obj | null = null with get, set
    member val Sections: obj | null = null with get, set
    member val Supersedes: obj | null = null with get, set
    member val SupersededBy: obj | null = null with get, set
    member val SpeechSituation: obj | null = null with get, set
    member val Transfer: obj | null = null with get, set
    member val Routing: obj | null = null with get, set
    member val DependsOn: obj | null = null with get, set
    member val Implementations: obj | null = null with get, set

/// <summary>Visibility and sovereignty contour of a concept (ADR 026 §3).</summary>
[<RequireQualifiedAccess>]
type Contour =
    | Personal
    | PersonalHuman
    | PersonalAi
    | Group
    | Public
    | Custom of string

    member this.WireValue =
        match this with
        | Personal -> "u"
        | PersonalHuman -> "u-human"
        | PersonalAi -> "u-ai"
        | Group -> "g"
        | Public -> "o"
        | Custom other -> other

[<RequireQualifiedAccess>]
module Contour =

    let parse (raw: string | null) : Contour option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            match raw.Trim().ToLowerInvariant() with
            | "u" -> Some Contour.Personal
            | "u-human" -> Some Contour.PersonalHuman
            | "u-ai" -> Some Contour.PersonalAi
            | "g" -> Some Contour.Group
            | "o" -> Some Contour.Public
            | other -> Some(Contour.Custom other)

    let toWire (contour: Contour) : string =
        match contour with
        | Contour.Personal -> "u"
        | Contour.PersonalHuman -> "u-human"
        | Contour.PersonalAi -> "u-ai"
        | Contour.Group -> "g"
        | Contour.Public -> "o"
        | Contour.Custom other -> other

    let isPersonal (contour: Contour) : bool =
        match contour with
        | Contour.Personal
        | Contour.PersonalHuman
        | Contour.PersonalAi -> true
        | _ -> false

    let allowsPublicExport (contour: Contour) : bool =
        match contour with
        | Contour.Public -> true
        | _ -> false

/// <summary>Memory loading layer of a concept (ADR 026 §3).</summary>
[<RequireQualifiedAccess>]
type MemoryLayer =
    | HotStub
    | L1
    | OnDemand
    | Custom of string

    member this.WireValue =
        match this with
        | HotStub -> "hot-stub"
        | L1 -> "l1"
        | OnDemand -> "on-demand"
        | Custom other -> other

[<RequireQualifiedAccess>]
module MemoryLayer =

    let parse (raw: string | null) : MemoryLayer option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            match raw.Trim().ToLowerInvariant() with
            | "hot-stub" | "hot" -> Some MemoryLayer.HotStub
            | "l1" -> Some MemoryLayer.L1
            | "on-demand" -> Some MemoryLayer.OnDemand
            | other -> Some(MemoryLayer.Custom other)

/// <summary>Epistemic basis of a knowledge claim (ADR 026 §3).</summary>
[<RequireQualifiedAccess>]
type EpistemicBasis =
    | Fact
    | Inference
    | Hypothesis
    | Synthesis
    | Custom of string

    member this.WireValue =
        match this with
        | Fact -> "fact"
        | Inference -> "inference"
        | Hypothesis -> "hypothesis"
        | Synthesis -> "synthesis"
        | Custom other -> other

[<RequireQualifiedAccess>]
module EpistemicBasis =

    let parse (raw: string | null) : EpistemicBasis option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            match raw.Trim().ToLowerInvariant() with
            | "fact" | "факт" -> Some EpistemicBasis.Fact
            | "inference" -> Some EpistemicBasis.Inference
            | "hypothesis" -> Some EpistemicBasis.Hypothesis
            | "synthesis" -> Some EpistemicBasis.Synthesis
            | other -> Some(EpistemicBasis.Custom other)

/// <summary>Confidence level of an epistemic claim.</summary>
[<RequireQualifiedAccess>]
type ConfidenceLevel =
    | Low
    | Medium
    | High
    | Custom of string

/// <summary>Structured epistemic provenance attached to a concept.</summary>
type EpistemicClaim =
    { Basis: EpistemicBasis
      Confidence: ConfidenceLevel option
      EvidenceType: string option
      FalsificationTrigger: string option }

/// <summary>Transfer boundary policy default (ADR 026 §3).</summary>
[<RequireQualifiedAccess>]
type TransferDefault =
    | Deny
    | Allow
    | AllowWithCheck
    | Custom of string

/// <summary>Structured transfer policy from a matrix concept.</summary>
type TransferPolicy =
    { Default: TransferDefault
      Boundary: string option
      FalsificationTrigger: string option }

/// <summary>Normalized section identifier declared in frontmatter <c>sections:</c>.</summary>
[<Struct>]
type SectionId =
    | SectionId of string
    member this.Value = let (SectionId v) = this in v

/// <summary>Normalized scope identifier.</summary>
[<Struct>]
type ScopeId =
    | ScopeId of string
    member this.Value = let (ScopeId v) = this in v

/// <summary>Normalized world/subworld address (<c>world.subworld</c>).</summary>
type WorldRef =
    { World: string
      Subworld: string option }

    member this.DottedId =
        match this.Subworld with
        | Some sw when not (String.IsNullOrWhiteSpace sw) -> $"{this.World}.{sw}"
        | _ -> this.World

[<RequireQualifiedAccess>]
module WorldRef =

    let parse (raw: string | null) : WorldRef option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            let trimmed = raw.Trim()
            match trimmed.IndexOf('.') with
            | idx when idx > 0 && idx < trimmed.Length - 1 ->
                Some
                    { World = trimmed.Substring(0, idx).Trim()
                      Subworld = Some(trimmed.Substring(idx + 1).Trim()) }
            | _ ->
                Some
                    { World = trimmed
                      Subworld = None }

    let matches (query: WorldRef) (target: WorldRef) : bool =
        String.Equals(query.World, target.World, StringComparison.OrdinalIgnoreCase)
        && match query.Subworld with
           | None -> true
           | Some qsw ->
               match target.Subworld with
               | Some tsw -> String.Equals(qsw, tsw, StringComparison.OrdinalIgnoreCase)
               | None -> false

/// <summary>Algebraic concept kind parsed from OKF frontmatter <c>type:</c>.</summary>
[<RequireQualifiedAccess>]
type ConceptKind =
    | Idea
    | Adr
    | Kb
    | KnowledgeCard
    | Note
    | Template
    | Index
    | Metric
    | AttestedComputation
    | Custom of string

    member this.WireValue =
        match this with
        | Idea -> "Idea"
        | Adr -> "ADR"
        | Kb -> "KB"
        | KnowledgeCard -> "Knowledge Card"
        | Note -> "Note"
        | Template -> "Template"
        | Index -> "Index"
        | Metric -> "Metric"
        | AttestedComputation -> "Attested Computation"
        | Custom other -> other

[<RequireQualifiedAccess>]
module ConceptKind =

    let parse (raw: string | null) : ConceptKind option =
        if String.IsNullOrWhiteSpace raw then
            None
        else
            let trimmed = raw.Trim()
            match trimmed.ToLowerInvariant() with
            | "idea" -> Some ConceptKind.Idea
            | "adr" -> Some ConceptKind.Adr
            | "kb" -> Some ConceptKind.Kb
            | "knowledge card" | "knowledge-card" | "knowledgebase" -> Some ConceptKind.KnowledgeCard
            | "note" -> Some ConceptKind.Note
            | "template" -> Some ConceptKind.Template
            | "index" -> Some ConceptKind.Index
            | "metric" -> Some ConceptKind.Metric
            | "attested computation" -> Some ConceptKind.AttestedComputation
            | _ -> Some(ConceptKind.Custom trimmed)

    let equals (a: ConceptKind) (b: ConceptKind) : bool =
        match a, b with
        | ConceptKind.Custom x, ConceptKind.Custom y -> String.Equals(x, y, StringComparison.OrdinalIgnoreCase)
        | _ -> a = b

[<RequireQualifiedAccess>]
module private AtlasProfileParser =

    let nonEmpty (raw: string | null) : string option =
        if String.IsNullOrWhiteSpace raw then None else Some(raw.Trim())

    let asStringList (raw: obj | null) : string list =
        match raw with
        | null -> []
        | :? string as s ->
            if String.IsNullOrWhiteSpace s then [] else [ s.Trim() ]
        | :? IEnumerable as seqObj ->
            [ for item in seqObj do
                  if not (isNull item) then
                      let s = string item
                      if not (String.IsNullOrWhiteSpace s) then
                          yield s.Trim() ]
        | other ->
            let s = string other
            if String.IsNullOrWhiteSpace s then [] else [ s.Trim() ]

    let asStringMap (raw: obj | null) : Map<string, obj> =
        match raw with
        | :? IDictionary as dict ->
            [ for entryObj in dict do
                  let entry = entryObj :?> DictionaryEntry
                  if not (isNull entry.Key) && not (isNull entry.Value) then
                      yield (string entry.Key).Trim().ToLowerInvariant(), entry.Value ]
            |> Map.ofList
        | _ -> Map.empty

    let parseUriRef (raw: string) : Uri option =
        nonEmpty raw
        |> Option.bind (fun trimmed ->
            match Uri.TryCreate(trimmed, UriKind.RelativeOrAbsolute) with
            | true, uri -> Some uri
            | false, _ -> None)

    let asUriRefs (raw: obj | null) : Uri list =
        asStringList raw |> List.choose parseUriRef

    let asImplementationUris (raw: obj | null) : Uri list =
        match raw with
        | :? IEnumerable as seqObj when not (raw :? string) ->
            seqObj
            |> Seq.cast<obj>
            |> Seq.choose (fun item ->
                match item with
                | null -> None
                | :? string as s -> parseUriRef s
                | other ->
                    asStringMap other
                    |> Map.tryFind "path"
                    |> Option.bind (fun v -> parseUriRef (string v)))
            |> Seq.toList
        | _ -> []

    let parseBasis (raw: string) : EpistemicBasis =
        EpistemicBasis.parse raw |> Option.defaultValue(EpistemicBasis.Custom raw)

    let resolveDomain (dto: AtlasProfileDto) : string option =
        nonEmpty dto.Domain
        |> Option.orElseWith (fun () ->
            asStringMap dto.Idea
            |> Map.tryFind "domain"
            |> Option.bind (fun v -> nonEmpty (string v)))
        |> Option.orElseWith (fun () ->
            asStringMap dto.Dod
            |> Map.tryFind "domain"
            |> Option.bind (fun v -> nonEmpty (string v)))

    let parseConfidence (raw: string) : ConfidenceLevel =
        match raw.Trim().ToLowerInvariant() with
        | "low" -> ConfidenceLevel.Low
        | "medium" -> ConfidenceLevel.Medium
        | "high" -> ConfidenceLevel.High
        | other -> ConfidenceLevel.Custom other

    let parseEpistemic (raw: obj | null) : EpistemicClaim option =
        match raw with
        | null -> None
        | :? string as s when not (String.IsNullOrWhiteSpace s) ->
            Some
                { Basis = parseBasis s
                  Confidence = None
                  EvidenceType = None
                  FalsificationTrigger = None }
        | other ->
            let map = asStringMap other
            match Map.tryFind "basis" map with
            | Some basisObj ->
                let basis = parseBasis (string basisObj)
                let confidence = Map.tryFind "confidence" map |> Option.map (fun v -> parseConfidence (string v))
                let evidenceType = Map.tryFind "evidence_type" map |> Option.bind (fun v -> nonEmpty (string v))
                let trigger = Map.tryFind "falsification_trigger" map |> Option.bind (fun v -> nonEmpty (string v))
                Some
                    { Basis = basis
                      Confidence = confidence
                      EvidenceType = evidenceType
                      FalsificationTrigger = trigger }
            | None -> None

    let parseTransfer (raw: obj | null) : TransferPolicy option =
        let map = asStringMap raw
        if Map.isEmpty map then
            None
        else
            let def =
                match Map.tryFind "default" map with
                | None -> TransferDefault.Deny
                | Some v ->
                    match (string v).Trim().ToLowerInvariant() with
                    | "deny" -> TransferDefault.Deny
                    | "allow" -> TransferDefault.Allow
                    | "allow-with-check" -> TransferDefault.AllowWithCheck
                    | other -> TransferDefault.Custom other
            let boundary = Map.tryFind "boundary" map |> Option.bind (fun v -> nonEmpty (string v))
            let trigger = Map.tryFind "falsification_trigger" map |> Option.bind (fun v -> nonEmpty (string v))
            Some
                { Default = def
                  Boundary = boundary
                  FalsificationTrigger = trigger }

/// <summary>Immutable, algebraically typed Atlas profile extension extracted from OKF frontmatter.</summary>
type AtlasProfile =
    { Project: string option
      Subproject: string option
      Aliases: string list
      Scope: ScopeId option
      Contour: Contour option
      Layer: MemoryLayer option
      World: WorldRef option
      RelatedWorlds: WorldRef list
      Domain: string option
      Language: string option
      Epistemic: EpistemicClaim option
      Sections: SectionId list
      Supersedes: Uri list
      SupersededBy: Uri list
      Transfer: TransferPolicy option
      DependsOn: Uri list
      Implementations: Uri list
      HasSpeechSituation: bool }

    member this.ScopeOrNull: string | null =
        match this.Scope with
        | Some s -> s.Value
        | None -> null

    member this.ProjectOrNull: string | null =
        match this.Project with
        | Some p -> p
        | None -> null

    member this.AliasList: IReadOnlyList<string> =
        this.Aliases :> IReadOnlyList<string>

    static member Empty: AtlasProfile =
        { Project = None
          Subproject = None
          Aliases = []
          Scope = None
          Contour = None
          Layer = None
          World = None
          RelatedWorlds = []
          Domain = None
          Language = None
          Epistemic = None
          Sections = []
          Supersedes = []
          SupersededBy = []
          Transfer = None
          DependsOn = []
          Implementations = []
          HasSpeechSituation = false }

    /// <summary>Convert a YAML-bound <see cref="AtlasProfileDto"/> into a strict immutable <see cref="AtlasProfile"/>.</summary>
    static member FromDto(dto: AtlasProfileDto | null) : AtlasProfile =
        if isNull dto then
            AtlasProfile.Empty
        else
            let world =
                AtlasProfileParser.nonEmpty dto.World
                |> Option.map (fun w ->
                    { World = w
                      Subworld = AtlasProfileParser.nonEmpty dto.Subworld })

            { Project = AtlasProfileParser.nonEmpty dto.Project
              Subproject = AtlasProfileParser.nonEmpty dto.Subproject
              Aliases = AtlasProfileParser.asStringList dto.Aliases
              Scope = AtlasProfileParser.nonEmpty dto.Scope |> Option.map ScopeId
              Contour = Contour.parse dto.Contour
              Layer = MemoryLayer.parse dto.Layer
              World = world
              RelatedWorlds = AtlasProfileParser.asStringList dto.RelatedWorlds |> List.choose WorldRef.parse
              Domain = AtlasProfileParser.resolveDomain dto
              Language = AtlasProfileParser.nonEmpty dto.Language
              Epistemic = AtlasProfileParser.parseEpistemic dto.Epistemic
              Sections = AtlasProfileParser.asStringList dto.Sections |> List.map SectionId
              Supersedes = AtlasProfileParser.asUriRefs dto.Supersedes
              SupersededBy = AtlasProfileParser.asUriRefs dto.SupersededBy
              Transfer = AtlasProfileParser.parseTransfer dto.Transfer
              DependsOn = AtlasProfileParser.asUriRefs dto.DependsOn
              Implementations = AtlasProfileParser.asImplementationUris dto.Implementations
              HasSpeechSituation = not (isNull dto.SpeechSituation) }

    /// <summary>Read and parse the Atlas profile directly from an OKF <see cref="ConceptDocument"/>.</summary>
    static member FromDocument(document: ConceptDocument) : AtlasProfile =
        if isNull (box document) then
            AtlasProfile.Empty
        else
            match document.GetProfile<AtlasProfileDto>() with
            | null -> AtlasProfile.Empty
            | dto -> AtlasProfile.FromDto dto
