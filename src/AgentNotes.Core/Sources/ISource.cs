#nullable enable

namespace AgentNotes.Core.Sources;

/// <summary>Loads a typed document from a backend (memory, file, embedded resource).</summary>
public interface ISource<out T>
{
    /// <summary>Stable identifier for diagnostics and merge tracing (e.g. <c>file:workspace-scope-map.md</c>).</summary>
    string SourceId { get; }

    T Load();
}
