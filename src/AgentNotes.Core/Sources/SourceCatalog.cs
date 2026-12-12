#nullable enable

using System.Text;

namespace AgentNotes.Core.Sources;

/// <summary>Factories and layer combinators for <see cref="ISource{T}"/> (KB ADR 028).</summary>
public static class SourceCatalog
{
    public static ISource<T> From<T>(T value, string? sourceId = null) =>
        new ValueSource<T>(sourceId ?? "value", value);

    public static ISource<T> From<T>(Func<T> loader, string? sourceId = null) =>
        new DelegateSource<T>(sourceId ?? "delegate", loader);

    public static ISource<TOut> FromText<TOut>(
        string text,
        IFormatReader<TOut> reader,
        string? sourceId = null) =>
        new TextSource<TOut>(sourceId ?? reader.FormatName, text, reader);

    public static ISource<TOut> FromFile<TOut>(
        string path,
        IFormatReader<TOut> reader,
        string? sourceId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromText(
            File.ReadAllText(path, Encoding.UTF8),
            reader,
            sourceId ?? $"file:{Path.GetFileName(path)}");
    }

    public static ISource<T> Merge<T>(
        ISource<T> baseline,
        ISource<T> overlay,
        Func<T, T, T> combiner,
        string? sourceId = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(combiner);
        return new MergedSource<T>(
            sourceId ?? $"{baseline.SourceId}+{overlay.SourceId}",
            baseline,
            overlay,
            combiner);
    }

    private sealed class ValueSource<T>(string sourceId, T value) : ISource<T>
    {
        public string SourceId { get; } = sourceId;
        public T Load() => value;
    }

    private sealed class DelegateSource<T>(string sourceId, Func<T> loader) : ISource<T>
    {
        public string SourceId { get; } = sourceId;
        public T Load() => loader();
    }

    private sealed class TextSource<TOut>(string sourceId, string text, IFormatReader<TOut> reader) : ISource<TOut>
    {
        public string SourceId { get; } = sourceId;
        public TOut Load() => reader.Read(text);
    }

    private sealed class MergedSource<T>(
        string sourceId,
        ISource<T> baseline,
        ISource<T> overlay,
        Func<T, T, T> combiner) : ISource<T>
    {
        public string SourceId { get; } = sourceId;
        public T Load() => combiner(baseline.Load(), overlay.Load());
    }
}
