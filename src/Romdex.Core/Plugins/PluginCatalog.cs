using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Options;
using Romdex.Contracts.Plugins;
using Romdex.Plugins.DatFolder;
using Romdex.Plugins.Hasheous;
using Romdex.Plugins.Igdb;
using Romdex.Plugins.Titledb;
using Romdex.Plugins.PlayStation;
using Romdex.Plugins.Nintendo3ds;
using Romdex.Plugins.XboxUnity;
using Romdex.Plugins.Libretro;
using Romdex.Plugins.ScreenScraper;
using Romdex.Plugins.TheGamesDb;
using Romdex.Plugins.Wikipedia;
using Romdex.Plugins.Redump;
using Romdex.Plugins.Romm;
using Romdex.Plugins.EmulatorJs;

namespace Romdex.Core.Plugins;

/// <summary>A plugin the core found, and whether it can be used.</summary>
/// <param name="Manifest">The plugin's manifest.</param>
/// <param name="Factory">Creates instances; null when the plugin was rejected.</param>
/// <param name="Source"><c>built-in</c>, or the plugin's folder.</param>
/// <param name="Rejection">Why the plugin can't be loaded, if it can't.</param>
public sealed record DiscoveredPlugin(PluginManifest Manifest, IPluginFactory? Factory, string Source, string? Rejection);

/// <summary>
/// Finds in-process plugins (catalogues, verifiers, metadata, connectors and players) at startup: the ones built into the core, plus every
/// assembly in a subfolder of the plugins folder. Plugins built for a contract the core doesn't support are listed
/// with the reason, but never instantiated.
/// </summary>
public sealed class PluginCatalog
{
    private static readonly Assembly[] BuiltIn = [typeof(DatFolderFactory).Assembly, typeof(RedumpFactory).Assembly, typeof(HasheousFactory).Assembly, typeof(WikipediaFactory).Assembly, typeof(LibretroThumbnailsFactory).Assembly, typeof(TheGamesDbFactory).Assembly, typeof(ScreenScraperFactory).Assembly, typeof(RommFactory).Assembly, typeof(EmulatorJsFactory).Assembly, typeof(IgdbFactory).Assembly, typeof(TitledbFactory).Assembly, typeof(PlayStationFactory).Assembly, typeof(Nintendo3dsFactory).Assembly, typeof(XboxUnityFactory).Assembly];

    private readonly Dictionary<string, DiscoveredPlugin> _plugins = new(StringComparer.Ordinal);

    public PluginCatalog(IOptions<RomdexOptions> options, ILogger<PluginCatalog> logger)
    {
        foreach (var assembly in BuiltIn)
            Register(assembly, "built-in", logger);

        var root = options.Value.PluginsPath;
        if (!Directory.Exists(root))
            return;
        foreach (var folder in Directory.EnumerateDirectories(root))
        foreach (var dll in Directory.EnumerateFiles(folder, "*.dll"))
        {
            try
            {
                var assembly = new PluginLoadContext(dll).LoadFromAssemblyPath(Path.GetFullPath(dll));
                Register(assembly, folder, logger);
            }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException or ReflectionTypeLoadException)
            {
                logger.LogDebug(e, "Skipped {Assembly}: not a loadable plugin assembly", dll);
            }
        }
    }

    public IEnumerable<DiscoveredPlugin> All => _plugins.Values;

    public DiscoveredPlugin? Find(string pluginId) => _plugins.GetValueOrDefault(pluginId);

    private void Register(Assembly assembly, string source, ILogger logger)
    {
        var factories = assembly.GetExportedTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IPluginFactory).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null);

        foreach (var type in factories)
        {
            var factory = (IPluginFactory)Activator.CreateInstance(type)!;
            var manifest = factory.Manifest;
            var rejection = Check(manifest);
            if (rejection is not null)
                logger.LogWarning("Plugin {Plugin} ({Source}) can't be loaded: {Reason}", manifest.Id, source, rejection);
            else if (_plugins.ContainsKey(manifest.Id))
                rejection = $"Another plugin with ID {manifest.Id} is already loaded.";

            if (!_plugins.ContainsKey(manifest.Id) || rejection is null)
                _plugins[manifest.Id] = new DiscoveredPlugin(manifest, rejection is null ? factory : null, source, rejection);
        }
    }

    private static string? Check(PluginManifest manifest)
    {
        if (manifest.Type == PluginType.Retrieval)
            return "Retriever plugins run in their own container and are added by URL, not loaded in process.";
        ContractVersion version;
        try
        {
            version = ContractVersion.Parse(manifest.ContractVersion);
        }
        catch (FormatException e)
        {
            return e.Message;
        }
        var supported = ContractVersions.For(manifest.Type);
        return supported.Supports(version)
            ? null
            : $"Built for {manifest.Type} contract {version}; this version of Romdex supports {supported.Major}.0 to {supported}.";
    }

    /// <summary>Loads a plugin's own dependencies privately, but shares the contracts with the core.</summary>
    private sealed class PluginLoadContext(string pluginPath) : AssemblyLoadContext(isCollectible: false)
    {
        private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is "Romdex.Contracts" || name.Name?.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) == true)
                return null;
            return _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
        }
    }
}
