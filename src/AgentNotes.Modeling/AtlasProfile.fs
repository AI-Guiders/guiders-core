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
    member val Language: string | null = null with get, set
    member val Epistemic: obj | null = null with get, set
    member val Sections: obj | null = null with get, set
    member val Supersedes: obj | null = null with get, set
    member val SupersededBy: obj | null = null with get, set
    member val SpeechSituation: obj | null = null with get, set
    member val Transfer: obj | null = null with get, set
    member val Routing: obj | null = null with get, set
    member val DependsOn: obj | null = null with get, set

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

    let parseBasis (raw: string) : EpistemicBasis =
        match raw.Trim().ToLowerInvariant() with
        | "fact" | "факт" -> EpistemicBasis.Fact
        | "inference" -> EpistemicBasis.Inference
        | "hypothesis" -> EpistemicBasis.Hypothesis
        | "synthesis" -> EpistemicBasis.Synthesis
        | other -> EpistemicBasis.Custom other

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
      RelatedWorlds: string list
      Language: string option
      Epistemic: EpistemicClaim option
      Sections: SectionId list
      Supersedes: string list
      SupersededBy: string list
      Transfer: TransferPolicy option
      DependsOn: string list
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
          Language = None
          Epistemic = None
          Sections = []
          Supersedes = []
          SupersededBy = []
          Transfer = None
          DependsOn = []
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
              RelatedWorlds = AtlasProfileParser.asStringList dto.RelatedWorlds
              Language = AtlasProfileParser.nonEmpty dto.Language
              Epistemic = AtlasProfileParser.parseEpistemic dto.Epistemic
              Sections = AtlasProfileParser.asStringList dto.Sections |> List.map SectionId
              Supersedes = AtlasProfileParser.asStringList dto.Supersedes
              SupersededBy = AtlasProfileParser.asStringList dto.SupersededBy
              Transfer = AtlasProfileParser.parseTransfer dto.Transfer
              DependsOn = AtlasProfileParser.asStringList dto.DependsOn
              HasSpeechSituation = not (isNull dto.SpeechSituation) }

    /// <summary>Read and parse the Atlas profile directly from an OKF <see cref="ConceptDocument"/>.</summary>
    static member FromDocument(document: ConceptDocument) : AtlasProfile =
        if isNull (box document) then
            AtlasProfile.Empty
        else
            match document.GetProfile<AtlasProfileDto>() with
            | null -> AtlasProfile.Empty
            | dto -> AtlasProfile.FromDto dto
