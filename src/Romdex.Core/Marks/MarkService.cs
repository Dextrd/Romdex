using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;

namespace Romdex.Core.Marks;

/// <summary>Each person's stars and ratings on games, as Melodex's are on songs, albums and artists.</summary>
public sealed class MarkService(RomdexDbContext db)
{
    public async Task<IReadOnlyList<ItemMark>> ListAsync(Guid user, CancellationToken ct) =>
        (await db.Marks.AsNoTracking().Where(m => m.UserId == user).ToListAsync(ct))
        .OrderByDescending(m => m.StarredAt ?? m.ChangedAt).Select(Info).ToList();

    /// <summary>The games this person has starred.</summary>
    public async Task<HashSet<Guid>> StarredAsync(Guid user, CancellationToken ct) =>
        (await db.Marks.AsNoTracking().Where(m => m.UserId == user && m.StarredAt != null).Select(m => m.ItemId).ToListAsync(ct)).ToHashSet();

    /// <summary>Stars, unstars or rates something; what's left of its mark, or null once it has neither.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A rating that isn't 0 to 5.</exception>
    public async Task<ItemMark?> SetAsync(Guid user, MarkKind kind, Guid id, SetMark change, CancellationToken ct)
    {
        if (change.Rating is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(change), "A rating is 1 to 5, or 0 to take it away.");
        try
        {
            return await ChangeAsync(user, kind, id, change, ct);
        }
        catch (DbUpdateException)
        {
            // A star and a rating given a moment apart both made its first mark; the one that lost changes the other's.
            db.ChangeTracker.Clear();
            return await ChangeAsync(user, kind, id, change, ct);
        }
    }

    private async Task<ItemMark?> ChangeAsync(Guid user, MarkKind kind, Guid id, SetMark change, CancellationToken ct)
    {
        var mark = await db.Marks.FirstOrDefaultAsync(m => m.UserId == user && m.Kind == kind && m.ItemId == id, ct);
        if (mark is null)
        {
            mark = new Mark { UserId = user, Kind = kind, ItemId = id };
            db.Marks.Add(mark);
        }
        if (change.Starred is { } starred)
            mark.StarredAt = starred ? mark.StarredAt ?? DateTime.UtcNow : null;
        if (change.Rating is { } rating)
            mark.Rating = rating == 0 ? null : rating;
        mark.ChangedAt = DateTime.UtcNow;
        var gone = mark.StarredAt is null && mark.Rating is null;
        if (gone)
        {
            if (db.Entry(mark).State == EntityState.Added)
                db.Entry(mark).State = EntityState.Detached;
            else
                db.Marks.Remove(mark);
        }
        await db.SaveChangesAsync(ct);
        return gone ? null : Info(mark);
    }

    /// <summary>Whether this person rates each platform's edition of a game separately, rather than the game for all of them.</summary>
    public async Task<bool> PerPlatformAsync(Guid user, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == user).Select(u => u.RatePerPlatform).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Rates each platform separately, or the game for all of them. Turned on, each edition without marks of its own
    /// starts with its game's; turned off, the game's are shown, and the editions' are kept for next time.
    /// </summary>
    public async Task SetPerPlatformAsync(Guid user, bool perPlatform, CancellationToken ct)
    {
        if (perPlatform && !await PerPlatformAsync(user, ct))
        {
            var games = await db.Marks.AsNoTracking().Where(m => m.UserId == user && m.Kind == MarkKind.CatalogueGame).ToListAsync(ct);
            var gameIds = games.Select(g => g.ItemId).ToList();
            var own = (await db.Marks.AsNoTracking().Where(m => m.UserId == user && m.Kind == MarkKind.Edition).Select(m => m.ItemId).ToListAsync(ct)).ToHashSet();
            foreach (var edition in await db.Editions.AsNoTracking().Where(e => gameIds.Contains(e.GameId)).Select(e => new { e.Id, e.GameId }).ToListAsync(ct))
                if (!own.Contains(edition.Id) && games.First(g => g.ItemId == edition.GameId) is var game)
                    db.Marks.Add(new Mark { UserId = user, Kind = MarkKind.Edition, ItemId = edition.Id, StarredAt = game.StarredAt, Rating = game.Rating });
        }
        await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(s => s.SetProperty(u => u.RatePerPlatform, perPlatform), ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A game's star and rating on a platform, as this person sees them: the game's, or with each platform rated separately, the edition's.</summary>
    public async Task<(bool Starred, int? Rating)> OfEditionAsync(Guid user, Guid editionId, Guid gameId, CancellationToken ct)
    {
        var (kind, id) = await PerPlatformAsync(user, ct) ? (MarkKind.Edition, editionId) : (MarkKind.CatalogueGame, gameId);
        var mark = await db.Marks.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == user && m.Kind == kind && m.ItemId == id, ct);
        return (mark?.StarredAt is not null, mark?.Rating);
    }

    /// <summary>Stars or rates a game on a platform: the game, or with each platform rated separately, the edition.</summary>
    public async Task<(bool Starred, int? Rating)> SetEditionAsync(Guid user, Guid editionId, Guid gameId, SetMark change, CancellationToken ct)
    {
        var mark = await PerPlatformAsync(user, ct)
            ? await SetAsync(user, MarkKind.Edition, editionId, change, ct)
            : await SetAsync(user, MarkKind.CatalogueGame, gameId, change, ct);
        return (mark?.StarredAt is not null, mark?.Rating);
    }

    /// <summary>The editions this person has starred, as they see stars: by game, or with each platform rated separately, by edition.</summary>
    public async Task<HashSet<Guid>> StarredEditionsAsync(Guid user, CancellationToken ct)
    {
        if (await PerPlatformAsync(user, ct))
            return (await db.Marks.AsNoTracking().Where(m => m.UserId == user && m.Kind == MarkKind.Edition && m.StarredAt != null).Select(m => m.ItemId).ToListAsync(ct))
                .ToHashSet();
        var games = db.Marks.Where(m => m.UserId == user && m.Kind == MarkKind.CatalogueGame && m.StarredAt != null).Select(m => m.ItemId);
        return (await db.Editions.AsNoTracking().Where(e => games.Contains(e.GameId)).Select(e => e.Id).ToListAsync(ct)).ToHashSet();
    }

    private static ItemMark Info(Mark mark) => new(mark.Kind, mark.ItemId, mark.StarredAt, mark.Rating);
}
