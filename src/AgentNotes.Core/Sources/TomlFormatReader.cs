#nullable enable

using System.Text.Json;
using Tomlyn;

namespace AgentNotes.Core.Sources;

/// <summary>TOML format reader backed by <c>Tomlyn</c> (KB ADR 028).</summary>
public sealed class TomlFormatReader<T> : IFormatReader<T> where T : class
{
    public static TomlSerializerOptions DefaultOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static TomlFormatReader<T> SnakeCase { get; } = new();

    private readonly TomlSerializerOptions _options;

    public TomlFormatReader(string? formatName = null, TomlSerializerOptions? options = null)
    {
        FormatName = formatName ?? "toml";
        _options = options ?? DefaultOptions;
    }

    public string FormatName { get; }

    public T Read(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        try
        {
            return TomlSerializer.Deserialize<T>(text, _options)
                ?? throw new InvalidOperationException("TOML document deserialized to null.");
        }
        catch (TomlException ex)
        {
            throw new InvalidOperationException($"Invalid TOML: {ex.Message}", ex);
        }
    }
}
