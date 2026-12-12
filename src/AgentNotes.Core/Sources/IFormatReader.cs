#nullable enable

namespace AgentNotes.Core.Sources;

/// <summary>Parses a text document into a typed model (YAML, Markdown, TOML, OKF concept).</summary>
public interface IFormatReader<out TOut>
{
    string FormatName { get; }

    TOut Read(string text);
}
