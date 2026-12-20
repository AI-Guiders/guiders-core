using OpenKnowledgeFormat;

namespace AgentNotes.Core;

/// <summary>
/// Heading-addressed section updates for UpdateConcept, addressed through the Markdig AST
/// (<see cref="ConceptDocument.ExtractOutline"/>): slugs, titles, levels and line extents come from
/// the parsed AST, so "headings" inside fenced code blocks are never mistaken for sections.
///
/// Two section notions live in the format and must not be confused:
/// - <c>section_id</c> — our marker blocks <c>&lt;!-- section:id --&gt;...&lt;!-- /section:id --&gt;</c> (<c>SectionMarkup</c>);
/// - <c>heading</c> / <c>insert_after_heading</c> — Markdown headings and the text between them.
///
/// Semantics:
/// - <c>heading</c> + <c>section_content</c>: the heading line is kept; the direct content under the
///   heading (until the next heading of ANY level) is replaced; nested subsections are preserved;
/// - <c>heading</c> + <c>delete_section</c>: the whole branch is removed (heading, direct content and
///   nested subsections, until the next heading with level &lt;= the matched heading's level);
/// - <c>insert_after_heading</c> + <c>section_content</c>: a new section (content includes its own
///   heading line) is inserted after the whole branch of the referenced heading; an empty key
///   appends at the end of the body.
///
/// Matching is by heading slug or literal title (the same keys as the okf_get section read param).
/// Unlike the read path, which takes the first match, writes require an unambiguous match and
/// report all matching slugs on collision.
/// </summary>
public sealed partial class NotesStorage
{
    /// <summary>Replaces the direct content under the matched heading; the heading line and nested subsections are preserved.</summary>
    internal string ReplaceSectionUnderHeading(string text, string headingKey, string newContent)
    {
        var doc = _conceptReader.Read(text);
        var section = ResolveHeadingSectionOrThrow(doc.ExtractOutline(), headingKey);
        var normalized = NormalizeSectionContent(newContent);

        var lines = text.Split('\n');
        var headingIndex = section.StartLine1Based - 1;
        var contentEndIndex = Math.Max(section.EndLine1Based, headingIndex + 1);
        var head = lines[..(headingIndex + 1)];
        var contentLines = normalized.Length == 0 ? [] : normalized.Split('\n');
        var tail = lines[contentEndIndex..];
        return string.Join('\n', head.Concat(contentLines).Concat(tail));
    }

    /// <summary>Removes the whole branch of the matched heading: heading, direct content and nested subsections.</summary>
    internal string DeleteHeadingBranch(string text, string headingKey)
    {
        var doc = _conceptReader.Read(text);
        var outline = doc.ExtractOutline();
        var section = ResolveHeadingSectionOrThrow(outline, headingKey);

        var lines = text.Split('\n');
        var start = section.StartLine1Based - 1;
        var end = BranchEndLineIndex(outline, section, lines.Length);
        return string.Join('\n', lines[..start].Concat(lines[end..]));
    }

    /// <summary>
    /// Inserts a new section (content includes its own heading line) after the whole branch of the
    /// referenced heading; an empty key appends at the end of the body. Blank-line separation is
    /// normalized around the insertion point.
    /// </summary>
    internal string InsertSectionAfterHeading(string text, string? afterHeadingKey, string newContent)
    {
        var normalized = NormalizeSectionContent(newContent);
        if (normalized.Length == 0)
            throw new ArgumentException("section_content is empty.");

        var lines = text.Split('\n');
        int insertIndex;
        if (string.IsNullOrWhiteSpace(afterHeadingKey))
        {
            insertIndex = lines.Length;
        }
        else
        {
            var doc = _conceptReader.Read(text);
            var outline = doc.ExtractOutline();
            var section = ResolveHeadingSectionOrThrow(outline, afterHeadingKey);
            insertIndex = BranchEndLineIndex(outline, section, lines.Length);
        }

        var result = new List<string>(lines[..insertIndex]);
        if (result.Count > 0 && result[^1].Trim().Length != 0)
            result.Add("");
        result.AddRange(normalized.Split('\n'));
        if (insertIndex < lines.Length && lines[insertIndex].Trim().Length != 0)
            result.Add("");
        result.AddRange(lines[insertIndex..]);
        return string.Join('\n', result);
    }

    /// <summary>Parses and normalizes new section content through the OKF AST; YAML frontmatter in section content is rejected.</summary>
    private string NormalizeSectionContent(string newContent)
    {
        var trimmed = newContent.TrimStart('\r', '\n');
        if (trimmed.Length == 0)
            return "";
        var doc = _conceptReader.Read(trimmed);
        if (doc.Frontmatter is not null)
            throw new ArgumentException("section_content must not contain YAML frontmatter.");
        return _conceptReader.Write(doc).TrimEnd('\r', '\n');
    }

    /// <summary>
    /// Resolves a heading by unique slug first, then by literal title. Writes require an
    /// unambiguous match; collisions report all candidate slugs with their line numbers.
    /// </summary>
    private static HeadingSection ResolveHeadingSectionOrThrow(ConceptOutline outline, string headingKey)
    {
        var byId = outline.Sections
            .Where(s => string.Equals(s.Id, headingKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byId.Count == 1)
            return byId[0];
        if (byId.Count > 1)
            throw HeadingSectionAmbiguous(headingKey, byId);

        var byTitle = outline.Sections
            .Where(s => string.Equals(s.Title, headingKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byTitle.Count == 1)
            return byTitle[0];
        if (byTitle.Count > 1)
            throw HeadingSectionAmbiguous(headingKey, byTitle);

        throw new ArgumentException(
            $"Heading section '{headingKey}' not found. Available headings: "
            + string.Join(", ", outline.Sections.Select(s => $"'{s.Id}' (line {s.StartLine1Based})")));
    }

    private static ArgumentException HeadingSectionAmbiguous(string headingKey, IReadOnlyList<HeadingSection> matches) =>
        new(
            $"Heading section '{headingKey}' is ambiguous ({matches.Count} matches). Use the unique slug of the target heading: "
            + string.Join(", ", matches.Select(s => $"'{s.Id}' (line {s.StartLine1Based})")));

    /// <summary>0-based exclusive end line of the heading's whole branch (until the next heading with level &lt;= the matched one, or EOF).</summary>
    private static int BranchEndLineIndex(ConceptOutline outline, HeadingSection section, int lineCount)
    {
        var boundary = outline.Sections
            .Where(s => s.StartLine1Based > section.StartLine1Based && s.Level <= section.Level)
            .Select(s => s.StartLine1Based - 1)
            .DefaultIfEmpty(lineCount)
            .Min();
        return Math.Min(boundary, lineCount);
    }
}
