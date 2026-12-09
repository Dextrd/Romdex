using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Contracts.Plugins.Connectors;
using Romdex.Contracts.Plugins.Index;
using Romdex.Contracts.Plugins.Metadata;
using Romdex.Contracts.Plugins.Players;
using Romdex.Core.Data;
using Romdex.Plugins.DatFolder;
using Romdex.Plugins.EmulatorJs;

namespace Romdex.Core.Plugins;

/// <summary>
/// Creates and caches live instances of configured in-process plugins. An instance is rebuilt when its settings
/// change; its HTTP client (and so its rate limit) lives as long as the instance.
/// </summary>
public sealed class PluginHost(
    PluginCatalog catalog,
    IOptions<RomdexOptions> options,
    IOptions<PluginHttpOptions> httpOptions,
    ILoggerFactory loggerFactory)
{
    private readonly ConcurrentDictionary<Guid, (string Settings, IPlugin Plugin)> _instances = new();

    public T Get<T>(PluginInstance instance) where T : class, IPlugin
    {
        var cached = _instances.AddOrUpdate(instance.Id,
            _ => (instance.SettingsJson, Create(instance)),
            (_, existing) => existing.Settings == instance.SettingsJson ? existing : (instance.SettingsJson, Create(instance)));
        return cached.Plugin as T
               ?? throw new InvalidOperationException($"Plugin {instance.PluginId} doesn't implement {typeof(T).Name}.");
    }

    /// <summary>
    /// The instance as it runs: with the settings of the plugin it borrows them from, if it does. Null when that
    /// plugin isn't set up, so this one can't run.
    /// </summary>
    public async Task<PluginInstance?> ResolveAsync(RomdexDbContext db, PluginInstance instance, CancellationToken ct)
    {
        if (catalog.Find(instance.PluginId)?.Manifest.UsesSettingsOf is not { } lender)
            return instance;
        var settings = await db.PluginInstances.Where(p => p.PluginId == lender).OrderBy(p => p.Priority)
            .Select(p => p.SettingsJson).FirstOrDefaultAsync(ct);
        return settings is null
            ? null
            : new PluginInstance
            {
                Id = instance.Id, PluginId = instance.PluginId, Type = instance.Type, Name = instance.Name,
                ContractVersion = instance.ContractVersion, SettingsJson = settings, Priority = instance.Priority, Enabled = instance.Enabled,
            };
    }

    private IPlugin Create(PluginInstance instance)
    {
        var plugin = catalog.Find(instance.PluginId)
                     ?? throw new InvalidOperationException($"Plugin {instance.PluginId} isn't installed.");
        if (plugin.Factory is null)
            throw new InvalidOperationException($"Plugin {instance.PluginId} can't be loaded: {plugin.Rejection}");

        var dataDirectory = Path.Combine(options.Value.DataPath, "plugins", instance.Id.ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        return plugin.Factory.Create(new PluginContext
        {
            Settings = JsonDocument.Parse(instance.SettingsJson).RootElement.Clone(),
            HttpClient = PluginHttp.CreateClient(httpOptions.Value, plugin.Manifest.MaxRequestsPerSecond),
            LoggerFactory = loggerFactory,
            DataDirectory = dataDirectory,
        });
    }
}

/// <summary>
/// The catalogues that are on, in the user's order: where two have a DAT for the same system, the first wins. There
/// may be none: Romdex then knows nothing of what exists, so nothing is missing and nothing can be verified.
/// </summary>
public sealed class IndexPlugins(RomdexDbContext db, PluginHost host)
{
    public const string DefaultsSetting = "index.defaults";

    /// <summary>
    /// Whether a verifier is on. Without one, nothing says whether a file is a good dump, so Romdex says nothing of it:
    /// no Verified or Unverified, and no Unverified tab in Review.
    /// </summary>
    public static Task<bool> AnyOnAsync(RomdexDbContext db, CancellationToken ct) =>
        db.PluginInstances.AnyAsync(p => p.Type == PluginType.Index && p.Enabled, ct);

    public async Task<IReadOnlyList<(PluginInstance Instance, IIndexPlugin Plugin)>> GetAllAsync(CancellationToken cancellationToken)
    {
        var instances = await db.PluginInstances
            .Where(p => p.Type == PluginType.Index && p.Enabled)
            .OrderBy(p => p.Priority)
            .ToListAsync(cancellationToken);
        return instances.Select(i => (i, host.Get<IIndexPlugin>(i))).ToList();
    }

    /// <summary>
    /// On first run, sets up the DAT folder as the catalogue, reading the folder Romdex was given, so DATs dropped in
    /// work out of the box. Only once: removed, it stays removed.
    /// </summary>
    public static async Task EnsureDefaultAsync(RomdexDbContext db, PluginCatalog catalog, RomdexOptions options)
    {
        if (await db.Settings.FindAsync(DefaultsSetting) is not null)
            return;
        db.Settings.Add(new Setting { Key = DefaultsSetting, ValueJson = "true" });
        if (!await db.PluginInstances.AnyAsync(p => p.Type == PluginType.Index) && catalog.Find(DatFolderFactory.PluginId) is { Factory: not null } found)
        {
            var settings = SettingsSchema.Defaults(found.Manifest.SettingsSchema);
            settings[DatFolderFactory.FolderSetting] = Path.GetFullPath(options.DatPath);
            db.PluginInstances.Add(new PluginInstance
            {
                PluginId = found.Manifest.Id,
                Type = PluginType.Index,
                Name = found.Manifest.Name,
                ContractVersion = found.Manifest.ContractVersion,
                SettingsJson = settings.ToJsonString(),
            });
        }
        await db.SaveChangesAsync();
    }
}

/// <summary>
/// The catalogues of games that are on, in the user's order. The first is the core catalogue, whose games are Romdex's;
/// the ones after it fill in what it lacks, such as a game's updates, added to its games rather than as games of their own.
/// </summary>
public sealed class CataloguePlugins(RomdexDbContext db, PluginHost host)
{
    /// <summary>Every catalogue that's on, the core catalogue first.</summary>
    public async Task<IReadOnlyList<ICataloguePlugin>> GetAllAsync(CancellationToken cancellationToken)
    {
        var instances = await db.PluginInstances
            .Where(p => p.Type == PluginType.Catalogue && p.Enabled)
            .OrderBy(p => p.Priority)
            .ToListAsync(cancellationToken);
        return instances.Select(host.Get<ICataloguePlugin>).ToList();
    }

    /// <summary>The core catalogue: the first that's on.</summary>
    public async Task<(PluginInstance Instance, ICataloguePlugin Plugin)?> GetActiveAsync(CancellationToken cancellationToken)
    {
        var instance = await db.PluginInstances
            .Where(p => p.Type == PluginType.Catalogue && p.Enabled)
            .OrderBy(p => p.Priority)
            .FirstOrDefaultAsync(cancellationToken);
        return instance is null ? null : (instance, host.Get<ICataloguePlugin>(instance));
    }
}

/// <summary>The metadata plugins that are on, in the user's order: the first that knows a dump wins.</summary>
public sealed class MetadataPlugins(RomdexDbContext db, PluginHost host)
{
    public async Task<IReadOnlyList<(PluginInstance Instance, IMetadataPlugin Plugin)>> GetAllAsync(CancellationToken cancellationToken)
    {
        var instances = await db.PluginInstances
            .Where(p => p.Type == PluginType.Metadata && p.Enabled)
            .OrderBy(p => p.Priority)
            .ToListAsync(cancellationToken);
        return instances.Select(i => (i, host.Get<IMetadataPlugin>(i))).ToList();
    }
}

/// <summary>The active connector, if one is set up: the enabled instance with the lowest priority.</summary>
public sealed class ConnectorPlugins(RomdexDbContext db, PluginHost host)
{
    public async Task<(PluginInstance Instance, IConnector Connector)?> GetActiveAsync(CancellationToken cancellationToken)
    {
        var instance = await db.PluginInstances
            .Where(p => p.Type == PluginType.Connector && p.Enabled)
            .OrderBy(p => p.Priority)
            .FirstOrDefaultAsync(cancellationToken);
        return instance is null ? null : (instance, host.Get<IConnector>(instance));
    }
}

/// <summary>
/// The players that are on, in the user's order: a game plays in the first that plays its system and answers. Their
/// health is asked at most once a minute each, as it's asked whenever a game's page is shown.
/// </summary>
public sealed class PlayerPlugins(RomdexDbContext db, PluginHost host, PlayerHealth health)
{
    public const string DefaultsSetting = "player.defaults";

    public async Task<IReadOnlyList<(PluginInstance Instance, IPlayer Player)>> GetAllAsync(CancellationToken cancellationToken)
    {
        var instances = await db.PluginInstances
            .Where(p => p.Type == PluginType.Player && p.Enabled)
            .OrderBy(p => p.Priority)
            .ToListAsync(cancellationToken);
        return instances.Select(i => (i, host.Get<IPlayer>(i))).ToList();
    }

    /// <summary>
    /// The player for a system: the first that plays it and is healthy, else the first that plays it, with what's wrong
    /// with it. Null when none plays it.
    /// </summary>
    public async Task<(PluginInstance Instance, IPlayer Player, PlayerSupport Support, HealthReport Health)?> ForAsync(PlayerSystem system,
        CancellationToken cancellationToken)
    {
        (PluginInstance, IPlayer, PlayerSupport, HealthReport)? first = null;
        foreach (var (instance, player) in await GetAllAsync(cancellationToken))
        {
            if (player.Supports(system) is not { } support)
                continue;
            var report = await health.CheckAsync(instance, player, cancellationToken);
            if (report.Status != HealthStatus.Unhealthy)
                return (instance, player, support, report);
            first ??= (instance, player, support, report);
        }
        return first;
    }

    /// <summary>
    /// On first run, sets up EmulatorJS as the player when Romdex was given the emulatorjs container's address, as its
    /// stack does, and as Romdex before players were plugins was. Only once: removed, it stays removed.
    /// </summary>
    public static async Task EnsureDefaultAsync(RomdexDbContext db, PluginCatalog catalog, RomdexOptions options)
    {
        if (await db.Settings.FindAsync(DefaultsSetting) is not null)
            return;
        db.Settings.Add(new Setting { Key = DefaultsSetting, ValueJson = "true" });
        if (!string.IsNullOrWhiteSpace(options.EmulatorUrl) && !await db.PluginInstances.AnyAsync(p => p.Type == PluginType.Player)
            && catalog.Find(EmulatorJsFactory.PluginId) is { Factory: not null } found)
        {
            var settings = SettingsSchema.Defaults(found.Manifest.SettingsSchema);
            settings[EmulatorJsFactory.UrlSetting] = options.EmulatorUrl.Trim();
            db.PluginInstances.Add(new PluginInstance
            {
                PluginId = found.Manifest.Id,
                Type = PluginType.Player,
                Name = found.Manifest.Name,
                ContractVersion = found.Manifest.ContractVersion,
                SettingsJson = settings.ToJsonString(),
            });
        }
        await db.SaveChangesAsync();
    }
}

/// <summary>Each player's health, asked at most once a minute, and again when its settings change.</summary>
public sealed class PlayerHealth
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, (DateTime At, string Settings, HealthReport Report)> _last = new();

    public async Task<HealthReport> CheckAsync(PluginInstance instance, IPlayer player, CancellationToken ct)
    {
        if (_last.TryGetValue(instance.Id, out var last) && last.Settings == instance.SettingsJson && DateTime.UtcNow - last.At < Every)
            return last.Report;
        HealthReport report;
        try
        {
            report = await player.CheckHealthAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            report = new HealthReport(HealthStatus.Unhealthy, e.Message);
        }
        _last[instance.Id] = (DateTime.UtcNow, instance.SettingsJson, report);
        return report;
    }
}
