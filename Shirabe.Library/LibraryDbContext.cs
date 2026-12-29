using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

using Shirabe.Library.Model;

namespace Shirabe.Library;

public class LibraryDbContext(DbContextOptions<LibraryDbContext> options) : DbContext(options)
{
    public DbSet<Artist> Artists => Set<Artist>();

    public DbSet<Release> Releases => Set<Release>();

    public DbSet<Recording> Recordings => Set<Recording>();

    public DbSet<MediaSource> MediaSources => Set<MediaSource>();

    public DbSet<ReleaseTrack> ReleaseTracks => Set<ReleaseTrack>();

    public DbSet<ArtistCredit> ArtistCredits => Set<ArtistCredit>();

    public DbSet<MetadataDefinition> MetadataDefinitions => Set<MetadataDefinition>();

    public DbSet<MetadataEntry> MetadataEntries => Set<MetadataEntry>();

    public DbSet<StoredMetadataDocument> MetadataDocuments => Set<StoredMetadataDocument>();

    public DbSet<Playlist> Playlists => Set<Playlist>();

    public DbSet<PlaylistEntry> PlaylistEntries => Set<PlaylistEntry>();

    public DbSet<SmartPlaylistChoice> SmartPlaylistChoices => Set<SmartPlaylistChoice>();

    public DbSet<PluginCover> PluginCovers => Set<PluginCover>();

    public DbSet<PlayEntry> Plays => Set<PlayEntry>();

    public DbSet<RecordingSection> RecordingSections => Set<RecordingSection>();

    public DbSet<MusicFolder> MusicFolders => Set<MusicFolder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Ids are generated in code (GUID v7), never by the database.
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
            entity.FindProperty("Id")!.ValueGenerated = ValueGenerated.Never;

        modelBuilder.Entity<MusicFolder>().HasIndex(f => f.Path).IsUnique();

        modelBuilder.Entity<MediaSource>(e =>
        {
            e.HasIndex(s => s.Uri).IsUnique();
            e.HasOne(s => s.Recording).WithMany(r => r.Sources).HasForeignKey(s => s.RecordingId);
        });

        modelBuilder.Entity<ReleaseTrack>(e =>
        {
            e.HasOne(t => t.Release).WithMany(r => r.Tracks).HasForeignKey(t => t.ReleaseId);
            e.HasOne(t => t.Recording).WithMany(r => r.ReleaseTracks).HasForeignKey(t => t.RecordingId);
        });

        modelBuilder.Entity<MetadataDefinition>(e =>
        {
            e.HasIndex(d => d.Key).IsUnique();
            e.Property(d => d.Type).HasConversion<string>(); // readable in the file, and safe if the enum is reordered
        });

        modelBuilder.Entity<MetadataEntry>(e =>
        {
            // Restrict, not cascade: personal data must never disappear as a side effect of deleting a recording.
            e.HasOne(m => m.Recording).WithMany().HasForeignKey(m => m.RecordingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(m => new { m.RecordingId, m.Layer, m.Key }).IsUnique();
            e.HasIndex(m => m.Key); // "which songs have this field", and the in-use checks for definitions
        });

        modelBuilder.Entity<StoredMetadataDocument>(e =>
        {
            // Restrict, as for fields: kept documents are not removed as a side effect of deleting a recording.
            e.HasOne(d => d.Recording).WithMany().HasForeignKey(d => d.RecordingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(d => new { d.RecordingId, d.Origin, d.Layer }).IsUnique();
        });

        modelBuilder.Entity<PlaylistEntry>(e =>
        {
            // Deleting a playlist takes its entries with it; Restrict keeps a recording that a playlist holds.
            e.HasOne<Playlist>().WithMany(p => p.Entries).HasForeignKey(x => x.PlaylistId);
            e.HasOne(x => x.Recording).WithMany().HasForeignKey(x => x.RecordingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.PlaylistId, x.Position });
        });

        modelBuilder.Entity<SmartPlaylistChoice>(e =>
        {
            // As for entries.
            e.HasOne<Playlist>().WithMany().HasForeignKey(x => x.PlaylistId);
            e.HasOne(x => x.Recording).WithMany().HasForeignKey(x => x.RecordingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.PlaylistId, x.RecordingId }).IsUnique();
        });

        modelBuilder.Entity<PluginCover>(e =>
        {
            e.HasOne<Recording>().WithMany().HasForeignKey(c => c.RecordingId);
            e.HasIndex(c => c.RecordingId).IsUnique();
            e.HasIndex(c => c.PluginId);
        });

        modelBuilder.Entity<PlayEntry>(e =>
        {
            // Restrict, as for other personal data.
            e.HasOne(p => p.Recording).WithMany().HasForeignKey(p => p.RecordingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(p => p.StartedUtcTicks);
        });

        modelBuilder.Entity<RecordingSection>(e =>
        {
            e.HasOne(s => s.Recording).WithMany().HasForeignKey(s => s.RecordingId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(s => s.RecordingId).IsUnique();
        });

        modelBuilder.Entity<ArtistCredit>(e =>
        {
            e.HasOne(c => c.Artist).WithMany().HasForeignKey(c => c.ArtistId);
            e.HasOne<Recording>().WithMany(r => r.Credits).HasForeignKey(c => c.RecordingId);
            e.HasOne<Release>().WithMany(r => r.Credits).HasForeignKey(c => c.ReleaseId);
            e.ToTable(t => t.HasCheckConstraint(
                "CK_ArtistCredit_exactly_one_owner", "(\"RecordingId\" IS NULL) <> (\"ReleaseId\" IS NULL)"));
        });
    }
}