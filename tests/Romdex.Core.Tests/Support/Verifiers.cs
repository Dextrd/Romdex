using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Romdex.Client;
using Romdex.Core.Library;

namespace Romdex.Core.Tests.Support;

/// <summary>
/// What the verifiers' DATs make of the library, as Romdex works it out inside: each DAT's titles (its own grouping of
/// dumps) and whether the library has them. Nothing outside sees these any more; tests check matching by them.
/// </summary>
public static class Verifiers
{
    /// <summary>Every DAT's system, as last worked out.</summary>
    public static async Task<IReadOnlyList<SystemView>> SystemsAsync(this WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LibraryViewBuilder>().GetAllAsync(CancellationToken.None);
    }

    /// <summary>A DAT's system by its name, such as <c>Nintendo - Game Boy</c>.</summary>
    public static async Task<SystemView> SystemAsync(this WebApplicationFactory<Program> factory, string name) =>
        (await factory.SystemsAsync()).Single(s => s.Summary.Name == name);

    /// <summary>Every DAT title, on every system.</summary>
    public static async Task<IReadOnlyList<TitleView>> TitlesAsync(this WebApplicationFactory<Program> factory) =>
        (await factory.SystemsAsync()).SelectMany(s => s.Titles).ToList();

    /// <summary>A DAT title by its name.</summary>
    public static async Task<TitleView> TitleAsync(this WebApplicationFactory<Program> factory, string name) =>
        (await factory.TitlesAsync()).Single(t => t.Name == name);

    /// <summary>How many of a system's titles, as shown, the library has whole.</summary>
    public static int Owned(this SystemView system) => system.Titles.Count(t => t.Shown && !t.Ignored && t.Status == TitleStatus.Owned);

    /// <summary>
    /// Romdex's ID for the game on a platform that the catalogue (a <see cref="StandInCatalogue"/>) names as given:
    /// kept, as starring it does. Marking links no DAT titles to it; linking a file to it does.
    /// </summary>
    public static async Task<Guid> EditionAsync(this RomdexClient api, string name, string platform)
    {
        await api.MarkCatalogueGameAsync(name, platform, new SetMark(Starred: true));
        var page = await api.GetCatalogueGamePageAsync(name, platform);
        return page!.EditionId!.Value;
    }
}
