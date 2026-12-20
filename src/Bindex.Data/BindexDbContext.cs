using Bindex.Data.Store;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data;

/// <summary>The canonical store: Bindex's own PostgreSQL database.</summary>
public sealed class BindexDbContext(DbContextOptions<BindexDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<SourceSystem> Sources => Set<SourceSystem>();
    public DbSet<CanonicalEntity> Entities => Set<CanonicalEntity>();
    public DbSet<EntityVersion> EntityVersions => Set<EntityVersion>();
    public DbSet<SourceRecord> SourceRecords => Set<SourceRecord>();
    public DbSet<Edge> Edges => Set<Edge>();
    public DbSet<AccessGrant> Grants => Set<AccessGrant>();
    public DbSet<Evidence> Evidence => Set<Evidence>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<AuditCheckpoint> AuditCheckpoints => Set<AuditCheckpoint>();
    public DbSet<PolicyFinding> PolicyFindings => Set<PolicyFinding>();
    public DbSet<ReviewRecord> ReviewItems => Set<ReviewRecord>();
    public DbSet<PlatformUser> PlatformUsers => Set<PlatformUser>();

    /// <summary>Keys that sign session cookies and protect stored secrets, shared by every API instance and kept across restarts.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<DataProtectionKey>(b => b.ToTable("data_protection_keys"));

        modelBuilder.Entity<PlatformUser>(b =>
        {
            b.ToTable("platform_users");
            b.Property(x => x.UserName).HasMaxLength(100);
            b.Property(x => x.NormalizedUserName).HasMaxLength(100);
            b.Property(x => x.DisplayName).HasMaxLength(200);
            b.Property(x => x.PasswordHash).HasMaxLength(500);
            b.HasIndex(x => x.NormalizedUserName).IsUnique();
        });

        modelBuilder.Entity<SourceSystem>(b =>
        {
            b.ToTable("sources");
            b.HasIndex(x => x.Name).IsUnique();
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.Kind).HasMaxLength(50);
            b.Property(x => x.ConnectionRef).HasMaxLength(200);
            b.Property(x => x.Settings).HasColumnType("jsonb");
            b.Property(x => x.SchemaFingerprint).HasMaxLength(64);
            b.Property(x => x.PausedReason).HasMaxLength(2000);
            b.Property(x => x.LastStatus).HasMaxLength(50);
            b.Property(x => x.LastError).HasMaxLength(4000);
        });

        modelBuilder.Entity<CanonicalEntity>(b =>
        {
            b.ToTable("entities");
            b.Property(x => x.CanonicalKey).HasMaxLength(500);
            b.HasIndex(x => new { x.Type, x.CanonicalKey }).IsUnique();
            b.HasMany(x => x.Versions).WithOne().HasForeignKey(v => v.EntityId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EntityVersion>(b =>
        {
            b.ToTable("entity_versions");
            b.Property(x => x.DisplayName).HasMaxLength(500);
            b.Property(x => x.Status).HasMaxLength(50);
            b.Property(x => x.Attributes).HasColumnType("jsonb");
            b.HasIndex(x => new { x.EntityId, x.ValidFrom });
            b.HasIndex(x => x.EntityId).IsUnique().HasFilter("valid_to IS NULL").HasDatabaseName("ux_entity_versions_current");
        });

        modelBuilder.Entity<SourceRecord>(b =>
        {
            b.ToTable("source_records");
            b.Property(x => x.SourceObject).HasMaxLength(300);
            b.Property(x => x.SourceKey).HasMaxLength(500);
            b.Property(x => x.RowHash).HasMaxLength(64);
            b.Property(x => x.Payload).HasColumnType("jsonb");
            b.HasIndex(x => new { x.SourceId, x.SourceObject, x.SourceKey }).IsUnique();
            b.HasIndex(x => x.EntityId);
            b.HasOne<SourceSystem>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<CanonicalEntity>().WithMany().HasForeignKey(x => x.EntityId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Edge>(b =>
        {
            b.ToTable("edges");
            b.Property(x => x.Type).HasMaxLength(50);
            b.Property(x => x.RuleId).HasMaxLength(100);
            b.Property(x => x.Properties).HasColumnType("jsonb");
            b.HasIndex(x => new { x.FromEntityId, x.ValidTo });
            b.HasIndex(x => new { x.ToEntityId, x.ValidTo });
            b.HasIndex(x => new { x.Type, x.FromEntityId, x.ToEntityId }).IsUnique()
                .HasFilter("valid_to IS NULL").HasDatabaseName("ux_edges_current");
            b.HasOne<CanonicalEntity>().WithMany().HasForeignKey(x => x.FromEntityId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<CanonicalEntity>().WithMany().HasForeignKey(x => x.ToEntityId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AccessGrant>(b =>
        {
            b.ToTable("grants");
            b.Property(x => x.Privilege).HasMaxLength(100);
            b.Property(x => x.Scope).HasMaxLength(200);
            b.HasIndex(x => new { x.PrincipalId, x.ValidTo });
            b.HasIndex(x => new { x.ResourceId, x.ValidTo });
            b.HasIndex(x => new { x.PrincipalId, x.Privilege, x.ResourceId, x.ViaEntityId }).IsUnique()
                .HasFilter("valid_to IS NULL").AreNullsDistinct(false).HasDatabaseName("ux_grants_current");
            b.HasOne<CanonicalEntity>().WithMany().HasForeignKey(x => x.PrincipalId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<CanonicalEntity>().WithMany().HasForeignKey(x => x.ResourceId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<CanonicalEntity>().WithMany().HasForeignKey(x => x.ViaEntityId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Evidence>(b =>
        {
            b.ToTable("evidence");
            b.HasIndex(x => new { x.OwnerKind, x.OwnerId });
            b.HasOne<SourceRecord>().WithMany().HasForeignKey(x => x.SourceRecordId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReviewRecord>(b =>
        {
            b.ToTable("review_items");
            b.Property(x => x.Kind).HasMaxLength(50);
            b.Property(x => x.Fingerprint).HasMaxLength(64);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.SourceObject).HasMaxLength(300);
            b.Property(x => x.RowKey).HasMaxLength(500);
            b.Property(x => x.Status).HasMaxLength(20);
            b.HasIndex(x => x.Fingerprint).IsUnique();
            b.HasIndex(x => new { x.Status, x.Kind });
        });

        modelBuilder.Entity<AuditEvent>(b =>
        {
            b.ToTable("audit_events");
            b.Property(x => x.EventType).HasMaxLength(50);
            b.Property(x => x.Actor).HasMaxLength(200);
            b.Property(x => x.Before).HasColumnType("jsonb");
            b.Property(x => x.After).HasColumnType("jsonb");
            b.HasIndex(x => x.OccurredAt);
            b.HasIndex(x => new { x.SubjectKind, x.SubjectId });
            b.HasIndex(x => x.ObservedAt);
        });

        modelBuilder.Entity<PolicyFinding>(b =>
        {
            b.ToTable("policy_findings");
            b.Property(x => x.RuleId).HasMaxLength(100);
            b.Property(x => x.Severity).HasMaxLength(20);
            b.Property(x => x.Message).HasMaxLength(1000);
            b.HasIndex(x => new { x.RuleId, x.SubjectId }).IsUnique().HasFilter("resolved_at IS NULL").HasDatabaseName("ux_policy_findings_open");
            b.HasIndex(x => x.ResolvedAt);
        });

        modelBuilder.Entity<AuditCheckpoint>(b =>
        {
            b.ToTable("audit_checkpoints");
            b.Property(x => x.ArchiveFile).HasMaxLength(500);
            b.Property(x => x.ArchiveSha256).HasMaxLength(64);
            b.HasIndex(x => x.LastEventId).IsUnique();
        });
    }
}
