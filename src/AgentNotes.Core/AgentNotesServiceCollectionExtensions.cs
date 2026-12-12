#nullable enable

using AgentNotes.Core.Sources;
using AgentNotes.Modeling;
using Markdig.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenKnowledgeFormat;

namespace AgentNotes.Core;

/// <summary>
/// DI registration for <c>AgentNotes.Core</c> services, <see cref="OpenKnowledgeFormat"/> with <see cref="AtlasProfileDto"/>,
/// and source readers (KB ADR 028).
/// </summary>
public static class AgentNotesServiceCollectionExtensions
{
    public static IServiceCollection AddAgentNotesCore(
        this IServiceCollection services,
        LocalSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (settings is not null)
        {
            services.TryAddSingleton(settings);
        }

        services.AddOpenKnowledgeFormat(okf => okf.UseProfile<AtlasProfileDto>());

        services.TryAddSingleton<MarkdownFormatReader>(sp =>
            new MarkdownFormatReader(pipeline: sp.GetRequiredService<Markdig.MarkdownPipeline>()));
        services.TryAddSingleton<IFormatReader<MarkdownDocument>>(sp =>
            sp.GetRequiredService<MarkdownFormatReader>());

        services.TryAddSingleton<NotesStorage>(sp =>
            new NotesStorage(
                sp.GetRequiredService<IConceptFormatReader>(),
                sp.GetRequiredService<IBundleValidator>()));

        return services;
    }
}
