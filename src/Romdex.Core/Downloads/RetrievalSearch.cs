using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Retrieval;
using Romdex.Core.Data;
using Romdex.Core.Plugins;
using DownloadState = Romdex.Core.Data.DownloadState;

namespace Romdex.Core.Downloads;

/// <summary>
/// Finding a title through the retrievers: every one that searches is asked at once, and what they offer is ranked.
/// Getting a title fetches the best offer straight away, as Melodex does, passing over what was turned away before.
/// </summary>
public sealed class RetrievalSearch(RomdexDbContext db, RetrievalPlugins plugins, RetrievalTargets targets, DownloadService downloads,
    Catalogue.Preferences preferences)
{
    /// <summary>A plugin that doesn't say how sure it is counts as this sure.</summary>
    private const double UnsaidScore = 0.8;

    /// <summary>Every retriever's offers for a title, best first, with what was turned away before marked. Null for no such title.</summary>
    /// <param name="regions">Only for dumps of these regions, as a request for some wanted regions is; null for every region.</param>
    /// <param name="includeNever">Dumps of regions never to be fetched too, to say what's offered of them.</param>
    public async Task<DownloadSearchResult?> SearchAsync(Guid titleId, Guid? dumpId, CancellationToken ct, IReadOnlyList<string>? regions = null,
        bool includeNever = false)
    {
        if (await targets.ForAsync(titleId, dumpId, ct, regions, includeNever) is not { } target)
            return null;
        return await SearchForAsync(target, null, await TurnedAwayAsync(d => d.TitleId == titleId, ct), ct);
    }

    /// <summary>
    /// Every retriever's offers for a game on a platform, by its name (contract 1.1), best first by the platform's region
    /// tiers and formats, with what was turned away before marked. Null for no such edition.
    /// </summary>
    public async Task<DownloadSearchResult?> SearchEditionAsync(Guid editionId, Guid? dumpId, CancellationToken ct, IReadOnlyList<string>? regions = null,
        bool includeNever = false) =>
        (await SearchEditionCoreAsync(editionId, dumpId, ct, regions, includeNever))?.Found;

    internal async Task<(RetrievalTarget Target, SystemPreferences Prefs, DownloadSearchResult Found)?> SearchEditionCoreAsync(Guid editionId, Guid? dumpId,
        CancellationToken ct, IReadOnlyList<string>? regions, bool includeNever)
    {
        if (await targets.ForEditionAsync(editionId, dumpId, ct, regions, includeNever) is not { } target)
            return null;
        var prefs = (await preferences.GetPlatformAsync(target.Platform!.Short, ct)).Preferences;
        return (target, prefs, await SearchForAsync(target, prefs, await TurnedAwayAsync(d => d.EditionId == editionId, ct), ct));
    }

    private async Task<DownloadSearchResult> SearchForAsync(RetrievalTarget target, SystemPreferences? prefs, Dictionary<(Guid, string), string> turnedAway,
        CancellationToken ct)
    {
        var searching = await plugins.WithAsync(RetrievalCapabilities.Search, ct);
        var answers = await Task.WhenAll(searching.Select(async p =>
        {
            try
            {
                return (p.Instance, Candidates: await p.Plugin.SearchAsync(target, 10, ct), Error: (string?)null);
            }
            catch (Exception e) when (e is RetrievalException or HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return (p.Instance, Candidates: (IReadOnlyList<Candidate>)[], Error: e.Message);
            }
        }));
        // The plugins come in your order, each with its best first; Rank keeps that order among equals.
        var offers = answers.SelectMany(a => a.Candidates.Select(c =>
            new DownloadOffer(a.Instance.Id, a.Instance.Name, c, turnedAway.GetValueOrDefault((a.Instance.Id, c.CandidateId))))).ToList();
        var problems = answers.Where(a => a.Error is not null).Select(a => $"{a.Instance.Name}: {a.Error}").ToList();
        if (searching.Count == 0)
            problems.Add("No retriever that searches is set up. Add one under Settings → Plugins.");
        return new DownloadSearchResult(Rank(offers, target, prefs), problems);
    }

    /// <summary>
    /// Gets a title, or one of its dumps: fetches the best offer that wasn't turned away before. Null for no such title;
    /// a result with nothing started says why.
    /// </summary>
    /// <param name="replaces">Library files what's fetched replaces, such as a bad dump: deleted once it's filed and verifies.</param>
    /// <param name="regions">Only dumps of these regions, as a request for some wanted regions is; null for every region.</param>
    /// <param name="requestId">The request it's an attempt for, if any.</param>
    public async Task<FetchResult?> FetchBestAsync(Guid titleId, Guid? dumpId, CancellationToken ct, IReadOnlyList<Guid>? replaces = null,
        IReadOnlyList<string>? regions = null, Guid? requestId = null)
    {
        if (await SearchAsync(titleId, dumpId, ct, regions) is not { } found)
            return null;
        var problems = found.Problems.ToList();
        // An offer the plugin says is a dump not to be fetched for this, such as of a region never to be, isn't fetched.
        var never = await targets.OutsideAsync(titleId, dumpId, ct, regions);
        var allowed = found.Offers.Where(o => o.Candidate.DumpName is not { } name || !never.Contains(name)).ToList();
        var best = allowed.FirstOrDefault(o => o.TurnedAway is null);
        if (best is null)
        {
            problems.Add(Nothing(found, allowed, regions));
            return new FetchResult(null, null, problems);
        }
        var instance = (await db.PluginInstances.FindAsync([best.PluginId], ct))!;
        var target = await targets.ForAsync(titleId, dumpId, ct, regions);
        var item = await downloads.FetchAsync(instance, best.Candidate, target, titleId, dumpId, ct, replaces, requestId);
        return new FetchResult(item, best, problems);
    }

    /// <summary>
    /// Gets a game on a platform, or one of the verifiers' dumps of it: fetches the best offer that wasn't turned away
    /// before, passing over those of regions never to be fetched or not asked for, and, with Verified dumps only, those
    /// whose source says they aren't. Null for no such edition; a result with nothing started says why.
    /// </summary>
    public async Task<FetchResult?> FetchBestEditionAsync(Guid editionId, Guid? dumpId, CancellationToken ct, IReadOnlyList<Guid>? replaces = null,
        IReadOnlyList<string>? regions = null, Guid? requestId = null)
    {
        if (await SearchEditionCoreAsync(editionId, dumpId, ct, regions, false) is not var (target, prefs, found))
            return null;
        var problems = found.Problems.ToList();
        var allowed = found.Offers.Where(o => Allowed(o.Candidate, target, prefs, regions)).ToList();
        var best = allowed.FirstOrDefault(o => o.TurnedAway is null);
        if (best is null)
        {
            problems.Add(Nothing(found, allowed, regions));
            return new FetchResult(null, null, problems);
        }
        var instance = (await db.PluginInstances.FindAsync([best.PluginId], ct))!;
        var item = await downloads.FetchAsync(instance, best.Candidate, target, null, dumpId, ct, replaces, requestId, editionId);
        return new FetchResult(item, best, problems);
    }

    private static string Nothing(DownloadSearchResult found, IReadOnlyList<DownloadOffer> allowed, IReadOnlyList<string>? regions) =>
        found.Offers.Count == 0 ? "Nothing was offered."
        : allowed.Count == 0 ? regions is { Count: > 0 } ? $"Nothing offered is of {string.Join(" or ", regions)}." : "Everything offered is of a region never to be fetched, or isn't verified."
        : "Everything offered was turned away before.";

    // Whether an offer for a game by its name may be fetched: the dump asked for always may; else not one only of
    // regions never to be fetched, nor, asked for some regions, one of none of them (World is of every one); and, with
    // Verified dumps only, not one whose source says it isn't. One whose region can't be told may.
    private static bool Allowed(Candidate candidate, RetrievalTarget target, SystemPreferences prefs, IReadOnlyList<string>? regions)
    {
        if (target.DumpName is { } asked && candidate.DumpName == asked)
            return true;
        if (target.VerifiedOnly && candidate.Verified == false)
            return false;
        var of = RegionsOf(candidate, target);
        if (of.Count == 0)
            return true;
        if (prefs.TierOf(of) == RegionTier.Never)
            return false;
        return regions is not { Count: > 0 }
            || of.Any(r => r.Equals(SystemPreferences.World, StringComparison.OrdinalIgnoreCase) || regions.Contains(r, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The regions an offer is of: its dump's, when it says which of the target's it is; else what the plugin says; else
    /// what its name says, as a No-Intro or Redump name says them.
    /// </summary>
    public static IReadOnlyList<string> RegionsOf(Candidate candidate, RetrievalTarget target)
    {
        if (candidate.DumpName is { } name && target.Dumps.FirstOrDefault(d => d.Name == name) is { } dump)
            return dump.Regions;
        if (candidate.Region is { Length: > 0 } region)
            return [region];
        return Catalogue.DumpNames.Parse(candidate.Name).Regions;
    }

    /// <summary>What's been fetched and turned away, by plugin and candidate, with why.</summary>
    private async Task<Dictionary<(Guid, string), string>> TurnedAwayAsync(System.Linq.Expressions.Expression<Func<Download, bool>> of, CancellationToken ct) =>
        (await db.Downloads.AsNoTracking().Where(of)
            .Where(d => d.PluginInstanceId != null && (d.State == DownloadState.Failed || d.State == DownloadState.Rejected
                || d.State == DownloadState.NeedsReview && (d.HeldFor == HoldReason.NotAskedFor || d.HeldFor == HoldReason.Unverified)))
            .OrderBy(d => d.UpdatedAt).Select(d => new { d.PluginInstanceId, d.CandidateId, d.Message }).ToListAsync(ct))
        .GroupBy(d => (d.PluginInstanceId!.Value, d.CandidateId)).ToDictionary(g => g.Key, g => g.Last().Message ?? "It was turned away before.");

    /// <summary>
    /// Offers in the order to try them: the dump asked for first; then, for a game asked for by its name, by the region
    /// each is of, by the platform's region tiers, one whose region can't be told after; then by the dump the plugin says
    /// it is, in the order you'd want the target's dumps, before offers that don't say; then one whose checksums the
    /// source vouches for; then one in a format the platform takes, the most wanted first; then how sure the plugin is.
    /// Among equals, your plugins' order, and each plugin's own.
    /// </summary>
    /// <param name="prefs">The platform's region tiers, for a target by name; null to rank by the target's dumps alone.</param>
    public static IReadOnlyList<DownloadOffer> Rank(IReadOnlyList<DownloadOffer> offers, RetrievalTarget target, SystemPreferences? prefs = null)
    {
        var order = target.Dumps.Select(d => d.Name).ToList();
        if (target.DumpName is { } asked)
            order = [asked, .. order.Where(n => n != asked)];
        int Asked(Candidate c) => target.DumpName is { } a && c.DumpName == a ? 0 : 1;
        int Place(Candidate c) => c.DumpName is { } name && order.IndexOf(name) is var at and >= 0 ? at : order.Count;
        int Region(Candidate c) => prefs is null ? 0 : RegionsOf(c, target) is { Count: > 0 } of ? prefs.RankOf(of) : int.MaxValue;
        int Format(Candidate c)
        {
            if (target.Formats is not { Count: > 0 } takes)
                return 0;
            var says = c.Formats ?? (c.Format is { } one ? [one] : []);
            return says.Select(f => takes.ToList().IndexOf(f.ToLowerInvariant())).Where(i => i >= 0).DefaultIfEmpty(takes.Count).Min();
        }
        return offers
            .OrderBy(o => Asked(o.Candidate))
            .ThenBy(o => Region(o.Candidate))
            .ThenBy(o => Place(o.Candidate))
            .ThenBy(o => o.Candidate.Verified == true ? 0 : 1)
            .ThenBy(o => Format(o.Candidate))
            .ThenByDescending(o => o.Candidate.Score ?? UnsaidScore)
            .ToList();
    }
}

/// <summary>What getting a title started, if anything, and why not.</summary>
public sealed record FetchResult(Download? Item, DownloadOffer? Offer, IReadOnlyList<string> Problems);
