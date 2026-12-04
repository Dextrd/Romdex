using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Catalogue;

namespace Romdex.Core.Tests.Support;

/// <summary>
/// A catalogue of games for tests that knows every game it's asked about: a game's ID is its name, and it came out on
/// every platform Romdex knows, in North America, Europe and Japan. Searching finds the game named so. Games given in
/// <see cref="Games"/> are answered as given instead.
/// </summary>
public sealed class StandInCatalogue : ICataloguePlugin
{
    /// <summary>Games answered as given, by their IDs, before any made up.</summary>
    public List<CatalogueGame> Games { get; set; } = [];

    /// <summary>The regions a made-up game came out in.</summary>
    public IReadOnlyList<string> Regions { get; set; } = [CatalogueRegions.NorthAmerica, CatalogueRegions.Europe, CatalogueRegions.Japan];

    public string Scheme => "igdb";

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy());

    public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CataloguePlatform>>(KnownSystems.All.Select(s => new CataloguePlatform(s.Short, s.Name, s.Short)).ToList());

    public Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Romdex asks live.");

    public Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken) =>
        Task.FromResult<CatalogueGame?>(Games.FirstOrDefault(g => g.Id == gameId) ?? Made(gameId));

    public Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
    {
        var words = text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var given = Games.Where(g => words.All(w => g.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        return Task.FromResult<IReadOnlyList<CatalogueGame>>(given.Count > 0 ? given.Take(limit).ToList() : [Made(text.Trim())]);
    }

    private CatalogueGame Made(string name) => new(name, name, CatalogueGameKind.Game,
        KnownSystems.All.SelectMany(s => Regions.Select(r => new CatalogueRelease(s.Short, r, "1990-01-01"))).ToList());
}
