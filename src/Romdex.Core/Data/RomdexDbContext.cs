using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Romdex.Core.Data;

public partial class RomdexDbContext(DbContextOptions<RomdexDbContext> options) : DbContext(options)
{
    /// <summary>
    /// SQLite options for every context. A list in a query (<c>ids.Contains(x)</c>) goes as one JSON parameter: by
    /// default EF Core makes a parameter per item, and SQLite refuses more than 32,766, which a big catalogue passes.
    /// </summary>
    public static void Sqlite(SqliteDbContextOptionsBuilder sqlite) =>
        sqlite.UseParameterizedCollectionMode(ParameterTranslationMode.Parameter);

    private static readonly TimeSpan WriteTurn = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Brings SQLite's statistics on the tables up to date where they're missing or have grown stale. Without them it can
    /// pick an index that reads a whole table where another would read a few rows, which on a big catalogue takes seconds
    /// a query. Each index is sampled on its own, so writes wait only a moment at a time.
    /// </summary>
    public async Task OptimiseAsync(CancellationToken ct = default)
    {
        var connection = Database.GetDbConnection();
        await Database.OpenConnectionAsync(ct);
        try
        {
            // Asked what it would analyse, across every table (0x10000), rather than letting it (0x01), which would take
            // every table at once.
            var tables = new List<string>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA optimize=0x10003;";
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    if (OptimiseTable().Match(reader.GetString(0)) is { Success: true } match)
                        tables.Add(match.Groups[1].Value);
            }
            foreach (var table in tables)
            {
                var indexes = new List<string>();
                await using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = $table;";
                    command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$table", table));
                    await using var reader = await command.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                        indexes.Add(reader.GetString(0));
                }
                foreach (var name in indexes.Count > 0 ? indexes : [table])
                {
                    // A pause between each, so writes waiting their turn get it: back to back, they'd seldom see it free.
                    await Task.Delay(WriteTurn, ct);
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"PRAGMA analysis_limit=400; ANALYZE \"{name.Replace("\"", "\"\"")}\";";
                    await command.ExecuteNonQueryAsync(ct);
                }
            }
        }
        finally
        {
            await Database.CloseConnectionAsync();
        }
        // Each connection reads the statistics when it opens, so the pooled ones are let go to take up the new ones.
        Microsoft.Data.Sqlite.SqliteConnection.ClearPool((Microsoft.Data.Sqlite.SqliteConnection)connection);
    }

    [System.Text.RegularExpressions.GeneratedRegex("^ANALYZE \"main\"\\.\"(.+)\"$")]
    private static partial System.Text.RegularExpressions.Regex OptimiseTable();

    public DbSet<PluginInstance> PluginInstances => Set<PluginInstance>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<BackgroundTask> BackgroundTasks => Set<BackgroundTask>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<Webhook> Webhooks => Set<Webhook>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<CatalogueSystem> Systems => Set<CatalogueSystem>();
    public DbSet<Title> Titles => Set<Title>();
    public DbSet<Dump> Dumps => Set<Dump>();
    public DbSet<DumpFile> DumpFiles => Set<DumpFile>();
    public DbSet<DumpArt> DumpArt => Set<DumpArt>();
    public DbSet<GameAbout> GameAbout => Set<GameAbout>();
    public DbSet<EditionArt> EditionArt => Set<EditionArt>();
    public DbSet<SeriesTile> SeriesTiles => Set<SeriesTile>();
    public DbSet<LibraryFile> LibraryFiles => Set<LibraryFile>();
    public DbSet<LibraryContent> LibraryContents => Set<LibraryContent>();
    public DbSet<LibraryMatch> LibraryMatches => Set<LibraryMatch>();
    public DbSet<ManualMatch> ManualMatches => Set<ManualMatch>();
    public DbSet<PastMatch> PastMatches => Set<PastMatch>();
    public DbSet<KeptIncomplete> KeptIncompletes => Set<KeptIncomplete>();
    public DbSet<Download> Downloads => Set<Download>();
    public DbSet<DownloadDump> DownloadDumps => Set<DownloadDump>();
    public DbSet<Request> Requests => Set<Request>();
    public DbSet<WishlistEntry> WishlistEntries => Set<WishlistEntry>();
    public DbSet<Mark> Marks => Set<Mark>();
    public DbSet<Platform> Platforms => Set<Platform>();
    public DbSet<PlatformSource> PlatformSources => Set<PlatformSource>();
    public DbSet<Game> Games => Set<Game>();
    public DbSet<Edition> Editions => Set<Edition>();
    public DbSet<EditionRelease> EditionReleases => Set<EditionRelease>();
    public DbSet<GameExternalId> GameExternalIds => Set<GameExternalId>();
    public DbSet<EditionSerial> EditionSerials => Set<EditionSerial>();
    public DbSet<CopyLink> CopyLinks => Set<CopyLink>();
    public DbSet<VerifiedCopy> VerifiedCopies => Set<VerifiedCopy>();
    public DbSet<NameLookup> NameLookups => Set<NameLookup>();
    public DbSet<DatLink> DatLinks => Set<DatLink>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PluginInstance>(e =>
        {
            e.HasIndex(p => new { p.Type, p.Priority });
        });

        modelBuilder.Entity<Setting>(e =>
        {
            e.HasKey(s => s.Key);
        });

        modelBuilder.Entity<BackgroundTask>(e =>
        {
            e.HasIndex(t => new { t.Status, t.CreatedAt });
        });

        modelBuilder.Entity<ApiKey>(e =>
        {
            e.HasIndex(k => k.Hash).IsUnique();
            e.HasOne(k => k.User).WithMany().HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<User>(e =>
        {
            e.HasIndex(u => u.NormalizedUsername).IsUnique();
        });

        modelBuilder.Entity<WebhookDelivery>(e =>
        {
            e.HasOne(d => d.Webhook).WithMany().OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(d => new { d.Status, d.NextAttemptAt });
            e.HasIndex(d => new { d.WebhookId, d.CreatedAt });
        });

        modelBuilder.Entity<CatalogueSystem>(e =>
        {
            e.HasIndex(s => s.Name).IsUnique();
            e.HasOne<PluginInstance>().WithMany().HasForeignKey(s => s.PluginInstanceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<CatalogueSystem>().WithMany().HasForeignKey(s => s.BiosForId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Title>(e =>
        {
            e.HasOne(t => t.System).WithMany(s => s.Titles).HasForeignKey(t => t.SystemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => new { t.SystemId, t.Key }).IsUnique();
        });

        modelBuilder.Entity<DumpArt>(e =>
        {
            e.HasKey(a => a.DumpId);
            e.HasOne<Dump>().WithOne().HasForeignKey<DumpArt>(a => a.DumpId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GameAbout>(e =>
        {
            // Kept by an edition's ID, or one made from the catalogue's IDs for a game not kept: nothing to point to.
            e.HasKey(a => a.TitleId);
        });

        modelBuilder.Entity<EditionArt>(e =>
        {
            e.HasKey(a => a.EditionId);
            e.HasOne<Edition>().WithOne().HasForeignKey<EditionArt>(a => a.EditionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SeriesTile>(e =>
        {
            e.HasKey(t => new { t.Scheme, t.NameKey });
            e.HasIndex(t => new { t.Scheme, t.SourceId });
        });

        modelBuilder.Entity<Dump>(e =>
        {
            e.HasOne<CatalogueSystem>().WithMany(s => s.Dumps).HasForeignKey(d => d.SystemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(d => d.Title).WithMany(t => t.Dumps).HasForeignKey(d => d.TitleId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(d => new { d.SystemId, d.Name }).IsUnique();
            e.HasIndex(d => d.TitleId);
        });

        modelBuilder.Entity<DumpFile>(e =>
        {
            e.HasOne(f => f.Dump).WithMany(d => d.Files).HasForeignKey(f => f.DumpId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(f => f.DumpId);
            e.HasIndex(f => f.Sha1);
            e.HasIndex(f => f.Md5);
            e.HasIndex(f => new { f.Crc32, f.Size });
        });

        modelBuilder.Entity<LibraryFile>(e =>
        {
            e.HasIndex(f => f.Path).IsUnique();
        });

        modelBuilder.Entity<LibraryContent>(e =>
        {
            e.HasOne(c => c.File).WithMany(f => f.Contents).HasForeignKey(c => c.LibraryFileId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => c.LibraryFileId);
            // For manual and past matches, which go by the library's own hashes.
            e.HasIndex(c => c.Sha1);
            e.HasIndex(c => c.HeaderlessSha1);
        });

        modelBuilder.Entity<LibraryMatch>(e =>
        {
            e.HasKey(m => new { m.ContentId, m.DumpFileId });
            e.HasOne(m => m.Content).WithMany(c => c.Matches).HasForeignKey(m => m.ContentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.DumpFile).WithMany().HasForeignKey(m => m.DumpFileId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => m.DumpFileId);
            e.HasOne(m => m.ManualMatch).WithMany().HasForeignKey(m => m.ManualMatchId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => m.ManualMatchId);
        });

        modelBuilder.Entity<ManualMatch>(e =>
        {
            e.HasIndex(m => m.Sha1);
            // A dump that leaves the DATs leaves its links naming what it was, for Review to show.
            e.HasOne(m => m.DumpFile).WithMany().HasForeignKey(m => m.DumpFileId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(m => m.Title).WithMany().HasForeignKey(m => m.TitleId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(m => m.DumpFileId);
            e.HasIndex(m => m.TitleId);
        });

        modelBuilder.Entity<PastMatch>(e =>
        {
            e.HasKey(m => new { m.Sha1, m.SystemName, m.DumpName, m.FileName });
        });

        modelBuilder.Entity<KeptIncomplete>(e =>
        {
            e.HasKey(k => k.DumpId);
            e.HasOne(k => k.Dump).WithOne().HasForeignKey<KeptIncomplete>(k => k.DumpId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Download>(e =>
        {
            e.HasOne<PluginInstance>().WithMany().HasForeignKey(i => i.PluginInstanceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Edition>().WithMany().HasForeignKey(i => i.EditionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Dump>().WithMany().HasForeignKey(i => i.WantedDumpId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(i => new { i.State, i.CreatedAt });
            e.HasIndex(i => new { i.PluginInstanceId, i.CandidateId });
            e.HasOne<Request>().WithMany(r => r.Attempts).HasForeignKey(i => i.RequestId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(i => i.RequestId);
        });

        modelBuilder.Entity<Mark>(e =>
        {
            e.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(m => m.Kind).HasConversion<string>();
            e.HasIndex(m => new { m.UserId, m.Kind, m.ItemId }).IsUnique();
        });

        modelBuilder.Entity<WishlistEntry>(e =>
        {
            e.HasOne<User>().WithMany().HasForeignKey(w => w.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Title>().WithMany().HasForeignKey(w => w.TitleId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Dump>().WithMany().HasForeignKey(w => w.DumpId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(w => new { w.UserId, w.TitleId }).IsUnique();
            e.HasOne<Edition>().WithMany().HasForeignKey(w => w.EditionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(w => new { w.UserId, w.EditionId }).IsUnique();
        });

        modelBuilder.Entity<Request>(e =>
        {
            e.HasOne<Dump>().WithMany().HasForeignKey(r => r.DumpId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Edition>().WithMany().HasForeignKey(r => r.EditionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.State, r.UpdatedAt });
        });

        modelBuilder.Entity<DownloadDump>(e =>
        {
            e.HasKey(d => new { d.DownloadId, d.DumpId });
            e.HasOne(d => d.Item).WithMany(i => i.Dumps).HasForeignKey(d => d.DownloadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(d => d.Dump).WithMany().HasForeignKey(d => d.DumpId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Platform>(e => e.HasIndex(p => p.Key).IsUnique());
        modelBuilder.Entity<PlatformSource>(e =>
        {
            e.HasKey(s => new { s.Scheme, s.SourceId });
            e.HasOne(s => s.Platform).WithMany(p => p.Sources).HasForeignKey(s => s.PlatformId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.PlatformId);
        });
        modelBuilder.Entity<Game>(e =>
        {
            e.HasIndex(g => new { g.Scheme, g.SourceId }).IsUnique();
            e.HasIndex(g => g.ParentGameId);
            e.HasOne<Game>().WithMany().HasForeignKey(g => g.ParentGameId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Game>().WithMany().HasForeignKey(g => g.VersionOfGameId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<Edition>(e =>
        {
            e.HasIndex(x => new { x.GameId, x.PlatformId }).IsUnique();
            e.HasIndex(x => x.PlatformId);
            e.HasOne(x => x.Game).WithMany(g => g.Editions).HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Platform).WithMany().HasForeignKey(x => x.PlatformId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<EditionRelease>(e =>
        {
            e.HasIndex(r => r.EditionId);
            e.HasOne<Edition>().WithMany(x => x.Releases).HasForeignKey(r => r.EditionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<EditionSerial>(e =>
        {
            e.HasKey(x => new { x.EditionId, x.Serial, x.Scheme });
            e.HasIndex(x => x.Serial);
            e.HasOne<Edition>().WithMany(x => x.Serials).HasForeignKey(x => x.EditionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<GameExternalId>(e =>
        {
            e.HasKey(x => new { x.GameId, x.Scheme });
            e.HasIndex(x => new { x.Scheme, x.Value });
            e.HasOne<Game>().WithMany(g => g.ExternalIds).HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CopyLink>(e =>
        {
            e.HasKey(x => x.Sha1);
            e.HasIndex(x => x.EditionId);
            e.HasOne(x => x.Edition).WithMany().HasForeignKey(x => x.EditionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VerifiedCopy>(e =>
        {
            e.HasKey(x => x.Sha1);
            e.HasIndex(x => x.EditionId);
            e.HasOne(x => x.Edition).WithMany().HasForeignKey(x => x.EditionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<NameLookup>(e => e.HasKey(x => new { x.Platform, x.Key }));
        modelBuilder.Entity<DatLink>(e =>
        {
            e.HasKey(x => x.TitleId);
            e.HasIndex(x => x.EditionId);
            e.HasOne(x => x.Title).WithMany().HasForeignKey(x => x.TitleId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Edition).WithMany().HasForeignKey(x => x.EditionId).OnDelete(DeleteBehavior.Cascade);
        });

        // Store enums as their names so the database stays readable and reordering members is safe.
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            // Flags stay numbers, so they can be combined and tested.
            if (type.IsEnum && !type.IsDefined(typeof(FlagsAttribute), false))
                property.SetProviderClrType(typeof(string));
        }
    }
}
