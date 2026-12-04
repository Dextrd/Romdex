using Microsoft.EntityFrameworkCore;
using Romdex.Core.Data;

namespace Romdex.Core.Catalogue;

/// <summary>A DAT title's game on its platform: the catalogue's edition it's linked to.</summary>
/// <param name="EditionId">The edition.</param>
/// <param name="Name">The game's name, as the catalogue has it.</param>
public sealed record LinkedEdition(Guid EditionId, string Name);

/// <summary>
/// Where DAT titles lead: the games they were matched to. A DAT's titles are its own grouping of dumps, kept for
/// checking; what people see of them is the game each was matched to.
/// </summary>
public static class DatLinked
{
    /// <summary>The edition each title is linked to, by title; titles linked to none are left out.</summary>
    public static async Task<Dictionary<Guid, LinkedEdition>> EditionsAsync(RomdexDbContext db, IEnumerable<Guid> titleIds, CancellationToken ct)
    {
        var ids = titleIds.Distinct().ToList();
        if (ids.Count == 0)
            return [];
        return (await db.DatLinks.AsNoTracking().Where(l => ids.Contains(l.TitleId))
                .Select(l => new { l.TitleId, l.EditionId, l.Edition!.Game!.Name }).ToListAsync(ct))
            .GroupBy(l => l.TitleId).ToDictionary(g => g.Key, g => new LinkedEdition(g.First().EditionId, g.First().Name));
    }
}
