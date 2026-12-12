namespace AgentNotes.Modeling

open System
open System.Text.RegularExpressions
open OpenKnowledgeFormat

/// <summary>Atlas-specific validation finding (section drift, contour leaks, path consistency).</summary>
type AtlasFinding =
    { RelativePath: string
      Code: string
      Message: string }

/// <summary>Pure functional validation rules for Atlas concepts (ADR 026).</summary>
[<RequireQualifiedAccess>]
module AtlasValidation =

    let private sectionOpenRegex =
        Regex(@"<!--\s*section:(?<id>[A-Za-z0-9._-]+)\s*-->", RegexOptions.Compiled ||| RegexOptions.CultureInvariant)

    let private sectionCloseRegex =
        Regex(@"<!--\s*/section:(?<id>[A-Za-z0-9._-]+)\s*-->", RegexOptions.Compiled ||| RegexOptions.CultureInvariant)

    /// <summary>Extract declared <c>&lt;!-- section:ID --&gt;</c> body markers in document order.</summary>
    let extractBodySectionMarkers (markdownText: string) : SectionId list =
        if String.IsNullOrEmpty markdownText then
            []
        else
            let opened =
                [ for m in sectionOpenRegex.Matches markdownText -> m.Groups["id"].Value ]
            let closed =
                [ for m in sectionCloseRegex.Matches markdownText -> m.Groups["id"].Value ]
                |> Set.ofList

            opened
            |> List.filter (fun id -> Set.contains id closed)
            |> List.distinctBy (fun s -> s.ToLowerInvariant())
            |> List.map SectionId

    /// <summary>Check consistency between frontmatter <c>sections:</c> registry and body section markers.</summary>
    let validateSectionRegistry (relativePath: string) (profile: AtlasProfile) (markdownText: string) : AtlasFinding list =
        let bodyMarkers = extractBodySectionMarkers markdownText
        if List.isEmpty profile.Sections && List.isEmpty bodyMarkers then
            []
        else
            let fmSet = profile.Sections |> List.map (fun s -> s.Value) |> Set.ofList
            let bodySet = bodyMarkers |> List.map (fun s -> s.Value) |> Set.ofList

            let missingInFm =
                Set.difference bodySet fmSet
                |> Set.toList
                |> List.map (fun id ->
                    { RelativePath = relativePath
                      Code = "ATLAS001"
                      Message = $"Body marker <!-- section:{id} --> is missing from frontmatter sections registry." })

            let missingInBody =
                Set.difference fmSet bodySet
                |> Set.toList
                |> List.map (fun id ->
                    { RelativePath = relativePath
                      Code = "ATLAS002"
                      Message = $"Frontmatter section '{id}' has no matching <!-- section:{id} --> ... <!-- /section:{id} --> block." })

            missingInFm @ missingInBody

    /// <summary>Check that concepts located under <c>personal/</c> do not declare public export contour <c>o</c>.</summary>
    let validateContourLocation (relativePath: string) (profile: AtlasProfile) : AtlasFinding list =
        let normalized = relativePath.Replace('\\', '/').TrimStart('/')
        match profile.Contour with
        | Some Contour.Public when normalized.StartsWith("personal/", StringComparison.OrdinalIgnoreCase) ->
            [ { RelativePath = relativePath
                Code = "ATLAS003"
                Message = "Concept under personal/ cannot declare contour: o (public)." } ]
        | _ -> []
