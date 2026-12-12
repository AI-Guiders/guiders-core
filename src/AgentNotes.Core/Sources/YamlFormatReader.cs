#nullable enable

using System.Text.Json;
using SharpYaml;

namespace AgentNotes.Core.Sources;

/// <summary>YAML 1.2 Core Schema format reader and writer backed by <c>SharpYaml</c> (KB ADR 028).</summary>
public sealed class YamlFormatReader<T> : IFormatReader<T?> where T : class
{
    public static YamlSerializerOptions DefaultOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull,
    };

    public static YamlFormatReader<T> Default { get; } = new();

    private readonly YamlSerializerOptions _options;

    public YamlFormatReader(string? formatName = null, YamlSerializerOptions? options = null)
    {
        FormatName = formatName ?? "yaml";
        _options = options ?? DefaultOptions;
    }

    public string FormatName { get; }

    public T? Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return YamlSerializer.Deserialize<T>(text, _options);
    }

    public string Write(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return YamlSerializer.Serialize(value, _options).TrimEnd('\r', '\n');
    }

    public bool TryRead(string? text, out T? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            result = YamlSerializer.Deserialize<T>(text, _options);
            return result is not null;
        }
        catch
        {
            result = null;
            return false;
        }
    }
}
