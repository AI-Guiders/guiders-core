#nullable enable

using Markdig;
using Markdig.Renderers.Roundtrip;
using Markdig.Syntax;

namespace AgentNotes.Core.Sources;

/// <summary>CommonMark + GFM format reader and writer backed by <c>Markdig</c> (KB ADR 028).</summary>
public sealed class MarkdownFormatReader : IFormatReader<MarkdownDocument>
{
    public static MarkdownPipeline DefaultPipeline { get; } = new MarkdownPipelineBuilder()
        .EnableTrackTrivia()
        .UsePipeTables()
        .UseFootnotes()
        .UseAutoLinks()
        .UseTaskLists()
        .Build();

    public static MarkdownFormatReader Default { get; } = new();

    private readonly MarkdownPipeline _pipeline;

    public MarkdownFormatReader(string? formatName = null, MarkdownPipeline? pipeline = null)
    {
        FormatName = formatName ?? "markdown";
        _pipeline = pipeline ?? DefaultPipeline;
    }

    public string FormatName { get; }

    public MarkdownDocument Read(string text) =>
        Markdown.Parse(text ?? string.Empty, _pipeline);

    public string Write(MarkdownDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var writer = new StringWriter();
        new RoundtripRenderer(writer).Render(document);
        return writer.ToString();
    }
}
