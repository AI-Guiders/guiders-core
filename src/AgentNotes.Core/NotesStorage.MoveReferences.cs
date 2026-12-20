using System.Text;
using System.Text.RegularExpressions;

namespace AgentNotes.Core;

/// <summary>
/// Reference rewriting for concept relocations (<c>okf_update</c> / <c>kb_update</c> with <c>move_to</c>).
///
/// Moving a concept changes its bundle-relative path, which makes three classes of references stale:
/// <list type="number">
/// <item>Markdown links in the <b>body of the moved card</b> — they are file-relative and must be
/// re-emitted relative to the new directory (hash fragments and link titles are preserved);</li>
/// <item>Markdown links in <b>other</b> bundle files whose href resolves to the moved path;</li>
/// <item>Bundle-root-relative path tokens in the <b>frontmatter of other concepts</b>
/// (<c>depends_on</c>, <c>proves</c>, <c>links</c>, ...), spelled with or without the
/// <c>.md</c> extension.</li>
/// </list>
/// Only references that literally resolve to the moved path (or, for the moved card itself, bundle
/// links in general) are touched: absolute URLs, pure anchors, hrefs escaping the bundle root,
/// similarly named files, plain prose mentions and fenced code blocks are left byte-identical.
///
/// Known limitations: markdown link syntax inside inline code spans (backticks) on a non-fenced
/// line is still rewritten; file-relative frontmatter references (non-root-relative spelling) in
/// other concepts are not rewritten. The post-write graph validation surfaces any residual stale
/// reference as a warning, so nothing is silently lost.
/// </summary>
public sealed partial class NotesStorage
{
    /// <summary>One bundle file whose text must be rewritten after a move (computed before the move, applied after it).</summary>
    private sealed record MoveReferenceRewrite(string RelativePath, string NewText, int FrontmatterReplacements, int LinkReplacements);

    internal enum LinkRewriteMode
    {
        /// <summary>Rewrite only hrefs resolving to the moved path; retarget them to the new path (other files).</summary>
        ReplaceMovedTarget,
        /// <summary>Re-emit every bundle link relative to the moved card's new directory; self-links follow the card (moved card body).</summary>
        ReemitBundleLinks,
    }

    private static readonly Regex InlineLinkRegex = new(@"\]\(\s*([^\s()<>""]+?)(\s+""[^""]*"")?\s*\)", RegexOptions.Compiled);
    private static readonly Regex ReferenceDefinitionRegex = new(@"^(\s*\[[^\]]+\]:\s*)(\S+)(.*)$", RegexOptions.Compiled);

    /// <summary>
    /// Rewrites body links of the moved card itself: hrefs are resolved relative to the old directory
    /// and re-emitted relative to the new directory. Frontmatter is left untouched: its references are
    /// bundle-root-relative and unaffected by the card's own move.
    /// </summary>
    internal static string RewriteMovedBodyLinks(string movedText, string oldRelPath, string newRelPath)
    {
        var oldCanon = NormalizeRelPathForRewrite(oldRelPath);
        var newCanon = NormalizeRelPathForRewrite(newRelPath);
        if (string.Equals(oldCanon, newCanon, StringComparison.Ordinal))
            return movedText;

        var lines = movedText.Split('\n');
        var frontmatterEnd = FindFrontmatterEnd(lines);
        var bodyStart = frontmatterEnd >= 0 ? frontmatterEnd + 1 : 0;
        var body = string.Join('\n', lines[bodyStart..]);
        var (newBody, _) = RewriteBodyRegion(body, ParentDir(oldCanon), ParentDir(newCanon), oldCanon, newCanon, LinkRewriteMode.ReemitBundleLinks);
        var head = string.Join('\n', lines[..bodyStart]);
        return head.Length == 0 ? newBody : head + "\n" + newBody;
    }

    /// <summary>
    /// Scans all markdown files of the bundle (except the moved card itself) and computes the rewritten
    /// text for every file that references the moved path. Runs BEFORE the move, so an I/O error aborts
    /// the whole operation cleanly; the caller must enforce git cleanliness (ADR-027) of every returned
    /// file before performing the move.
    /// </summary>
    private static IReadOnlyList<MoveReferenceRewrite> CollectMoveReferenceRewrites(string bundleDir, string oldRelPath, string newRelPath)
    {
        var oldCanon = NormalizeRelPathForRewrite(oldRelPath);
        var newCanon = NormalizeRelPathForRewrite(newRelPath);
        if (string.Equals(oldCanon, newCanon, StringComparison.Ordinal))
            return [];

        var prefilter = Path.GetFileNameWithoutExtension(oldCanon);
        var pending = new List<MoveReferenceRewrite>();
        foreach (var file in Directory.EnumerateFiles(bundleDir, "*.md", SearchOption.AllDirectories))
        {
            var relative = ToBundleRelativePath(bundleDir, file);
            if (string.Equals(relative, oldCanon, StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(file, Encoding.UTF8);
            if (!text.Contains(prefilter, StringComparison.Ordinal))
                continue;
            var (newText, frontmatterCount, linkCount) = RewriteReferencesInText(text, ParentDir(relative), oldCanon, newCanon);
            if (frontmatterCount + linkCount > 0)
                pending.Add(new MoveReferenceRewrite(relative, newText, frontmatterCount, linkCount));
        }

        return pending;
    }

    /// <summary>Writes the pre-computed rewrites after the move, mirroring the tag-index and git-commit handling of a regular update.</summary>
    private void ApplyMoveReferenceRewrites(string root, IReadOnlyList<MoveReferenceRewrite> pending)
    {
        foreach (var rewrite in pending)
        {
            var fullPath = GetKnowledgeFilePathFromRoot(root, rewrite.RelativePath);
            File.WriteAllText(fullPath, rewrite.NewText, Utf8NoBom);
            InvalidateKnowledgeTagIndex(root, rewrite.RelativePath);
            GitCommitKnowledge(root, fullPath, $"move-ref-rewrite {rewrite.RelativePath}");
        }
    }

    /// <summary>
    /// Rewrites references in one non-moved file: bundle-root-relative path tokens inside frontmatter
    /// (with and without the .md extension, boundary-guarded) and markdown links in the body whose
    /// href resolves to the moved path.
    /// </summary>
    internal static (string Text, int FrontmatterReplacements, int LinkReplacements) RewriteReferencesInText(
        string text, string fileDir, string oldCanon, string newCanon)
    {
        var lines = text.Split('\n');
        var frontmatterEnd = FindFrontmatterEnd(lines);
        var mdRegex = new Regex(@"(?<![\w./\-])" + Regex.Escape(oldCanon) + @"(?![\w./\-])");
        var oldStem = oldCanon.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? oldCanon[..^3] : null;
        var newStem = newCanon.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? newCanon[..^3] : null;
        Regex? stemRegex = oldStem is not null && newStem is not null && !string.Equals(oldStem, newStem, StringComparison.Ordinal)
            ? new Regex(@"(?<![\w./\-])" + Regex.Escape(oldStem) + @"(?![\w./\-])")
            : null;

        var result = new string[lines.Length];
        var frontmatterCount = 0;
        var linkCount = 0;
        var inFence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (i <= frontmatterEnd)
            {
                var (newLine, replacements) = RewriteFrontmatterLine(line, mdRegex, stemRegex, newCanon, newStem);
                result[i] = newLine;
                frontmatterCount += replacements;
                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                result[i] = line;
                continue;
            }
            if (inFence)
            {
                result[i] = line;
                continue;
            }

            var (rewrittenLine, links) = RewriteLinksInLine(line, fileDir, fileDir, oldCanon, newCanon, LinkRewriteMode.ReplaceMovedTarget);
            result[i] = rewrittenLine;
            linkCount += links;
        }

        return (string.Join('\n', result), frontmatterCount, linkCount);
    }

    private static (string Line, int Count) RewriteFrontmatterLine(string line, Regex mdRegex, Regex? stemRegex, string newCanon, string? newStem)
    {
        var count = 0;
        var current = mdRegex.Replace(line, _ =>
        {
            count++;
            return newCanon;
        });
        if (stemRegex is not null && newStem is not null)
        {
            current = stemRegex.Replace(current, _ =>
            {
                count++;
                return newStem;
            });
        }

        return (current, count);
    }

    /// <summary>Re-emit mode: every resolvable bundle link is emitted relative to the moved card's new directory; self-links follow the card to its new path.</summary>
    internal static (string Text, int LinkReplacements) RewriteBodyRegion(
        string body, string resolveDir, string emitDir, string oldCanon, string newCanon, LinkRewriteMode mode)
    {
        var lines = body.Split('\n');
        var result = new string[lines.Length];
        var count = 0;
        var inFence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                result[i] = line;
                continue;
            }
            if (inFence)
            {
                result[i] = line;
                continue;
            }

            var (rewrittenLine, links) = RewriteLinksInLine(line, resolveDir, emitDir, oldCanon, newCanon, mode);
            result[i] = rewrittenLine;
            count += links;
        }

        return (string.Join('\n', result), count);
    }

    private static (string Line, int Count) RewriteLinksInLine(
        string line, string resolveDir, string emitDir, string oldCanon, string newCanon, LinkRewriteMode mode)
    {
        var count = 0;
        var newCanonSansMd = newCanon.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? newCanon[..^3] : newCanon;

        string? TryEmit(string href, string suffix)
        {
            var (canon, hash, hadMd) = ResolveHref(resolveDir, href);
            if (canon is null)
                return null;

            switch (mode)
            {
                case LinkRewriteMode.ReplaceMovedTarget:
                    var isMovedTarget = string.Equals(canon, oldCanon, StringComparison.Ordinal)
                        || (!hadMd && string.Equals(canon + ".md", oldCanon, StringComparison.Ordinal));
                    if (!isMovedTarget)
                        return null;
                    count++;
                    return "](" + MakeRelativeHref(emitDir, hadMd ? newCanon : newCanonSansMd) + hash + suffix + ")";
                case LinkRewriteMode.ReemitBundleLinks:
                    var isSelf = string.Equals(canon, oldCanon, StringComparison.Ordinal)
                        || (!hadMd && string.Equals(canon + ".md", oldCanon, StringComparison.Ordinal));
                    var target = isSelf ? (hadMd ? newCanon : newCanonSansMd) : canon;
                    count++;
                    return "](" + MakeRelativeHref(emitDir, target) + hash + suffix + ")";
                default:
                    return null;
            }
        }

        var inline = InlineLinkRegex.Replace(line, match =>
        {
            var href = match.Groups[1].Value;
            if (href.StartsWith('#'))
                return match.Value;
            return TryEmit(href, match.Groups[2].Value) ?? match.Value;
        });

        var definition = ReferenceDefinitionRegex.Match(inline);
        if (definition.Success)
        {
            var href = definition.Groups[2].Value;
            if (!href.StartsWith('#'))
            {
                var replaced = TryEmit(href, "");
                if (replaced is not null)
                {
                    var hrefGroup = definition.Groups[2];
                    inline = inline[..hrefGroup.Index] + replaced[2..^1] + inline[(hrefGroup.Index + hrefGroup.Length)..];
                }
            }
        }

        return (inline, count);
    }

    /// <summary>
    /// Resolves a markdown href against <paramref name="fromDir"/> within the bundle.
    /// Returns null for absolute URLs, pure anchors, empty paths and paths escaping the bundle root.
    /// </summary>
    internal static (string? Canon, string Hash, bool HadMd) ResolveHref(string fromDir, string href)
    {
        var hashIndex = href.IndexOf('#', StringComparison.Ordinal);
        var hash = hashIndex >= 0 ? href[hashIndex..] : "";
        var path = hashIndex >= 0 ? href[..hashIndex] : href;
        if (path.Length == 0)
            return (null, hash, false);
        if (path.Contains("://", StringComparison.Ordinal) || path.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return (null, hash, false);

        var rooted = path.StartsWith('/') || path.StartsWith('\\');
        var segments = new List<string>();
        if (!rooted && !string.IsNullOrEmpty(fromDir))
            segments.AddRange(fromDir.Split('/', StringSplitOptions.RemoveEmptyEntries));
        segments.AddRange(path.Split('/', StringSplitOptions.RemoveEmptyEntries));

        var stack = new List<string>();
        foreach (var segment in segments)
        {
            if (segment == ".")
                continue;
            if (segment == "..")
            {
                if (stack.Count == 0)
                    return (null, hash, false);
                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack.Add(segment);
            }
        }

        if (stack.Count == 0)
            return (null, hash, false);
        return (string.Join('/', stack), hash, path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Relative href from <paramref name="fromDir"/> to a bundle-root-relative canonical path.</summary>
    internal static string MakeRelativeHref(string fromDir, string targetCanon)
    {
        var from = string.IsNullOrEmpty(fromDir) ? [] : fromDir.Split('/');
        var to = targetCanon.Split('/');
        var common = 0;
        while (common < from.Length && common < to.Length - 1 && string.Equals(from[common], to[common], StringComparison.Ordinal))
            common++;

        var parts = new List<string>();
        for (var i = common; i < from.Length; i++)
            parts.Add("..");
        for (var i = common; i < to.Length; i++)
            parts.Add(to[i]);
        return string.Join('/', parts);
    }

    private static int FindFrontmatterEnd(string[] lines)
    {
        if (lines.Length == 0 || lines[0].TrimEnd('\r') != "---")
            return -1;
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd('\r') is "---" or "...")
                return i;
        }

        return -1;
    }

    private static string NormalizeRelPathForRewrite(string raw) => raw.Replace('\\', '/').TrimStart('/');

    private static string ParentDir(string relCanon)
    {
        var index = relCanon.LastIndexOf('/');
        return index < 0 ? "" : relCanon[..index];
    }

    private static string ToBundleRelativePath(string bundleDir, string fullPath) =>
        Path.GetRelativePath(bundleDir, fullPath).Replace('\\', '/').TrimStart('/');
}
