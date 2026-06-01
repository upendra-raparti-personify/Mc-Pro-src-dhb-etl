using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models;

namespace MCProHistoryMigration.Infrastructure.MigrationDatabase;

/// <summary>
/// DbContext for the migration tracking database (MySQL 8.0+).
/// </summary>
public class MigrationDbContext : DbContext
{
    public MigrationDbContext(DbContextOptions<MigrationDbContext> options) : base(options)
    {
    }

    public DbSet<Migration_Jobs> MigrationJobs { get; set; } = null!;
    public DbSet<migration_batches> MigrationBatches { get; set; } = null!;
    public DbSet<MigrationRecord> MigrationRecords { get; set; } = null!;
    public DbSet<PersonDataHubIdMapping> PersonDataHubIdMappings { get; set; } = null!;
    public DbSet<BulkMigrationRun> BulkMigrationRuns { get; set; } = null!;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Ensure all DateTime values round-trip as UTC with Pomelo / MySQL
        configurationBuilder
            .Properties<DateTime>()
            .HaveConversion<UtcDateTimeConverter>();

        configurationBuilder
            .Properties<DateTime?>()
            .HaveConversion<UtcNullableDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // In Pomelo EF Core for MySQL, HasDefaultSchema maps to the MySQL database name.
        // Ensure the connection string targets the correct database.
        modelBuilder.HasDefaultSchema("datahub");

        // ── migration_jobs ────────────────────────────────────────────────────
        modelBuilder.Entity<Migration_Jobs>(entity =>
        {
            entity.HasKey(e => e.MigrationId);
            entity.ToTable("migration_jobs", "datahub");

            entity.Property(e => e.MigrationId).HasColumnName("migration_id");
            entity.Property(e => e.ClientId).HasColumnName("client_id").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Entities).HasColumnName("entities")
                .HasConversion(
                    v => string.Join(',', v),
                    v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList())
                .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<string>>(
                    (a, b) => a != null && b != null && a.SequenceEqual(b),
                    v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())),
                    v => v.ToList()));
            entity.Property(e => e.FilterStartDate).HasColumnName("filter_start_date");
            entity.Property(e => e.FilterEndDate).HasColumnName("filter_end_date");
            entity.Property(e => e.Status).HasColumnName("status").HasConversion<string>();
            entity.Property(e => e.TotalRecords).HasColumnName("total_records");
            entity.Property(e => e.ProcessedCount).HasColumnName("processed_count");
            entity.Property(e => e.SuccessCount).HasColumnName("success_count");
            entity.Property(e => e.FailedCount).HasColumnName("failed_count");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at");
            entity.Property(e => e.ErrorMessage).HasColumnName("error_message");
            entity.Property(e => e.BulkRunId).HasColumnName("bulk_run_id");
            entity.Property(e => e.Phase).HasColumnName("phase");

            entity.HasIndex(e => new { e.ClientId, e.Status });
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.BulkRunId);
        });

        // ── migration_batches ─────────────────────────────────────────────────
        modelBuilder.Entity<migration_batches>(entity =>
        {
            entity.HasKey(e => e.BatchId);
            entity.ToTable("migration_batches", "datahub");

            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.MdpClientId).HasColumnName("mdp_client_id");
            entity.Property(e => e.MigrationId).HasColumnName("migration_id");
            entity.Property(e => e.EntityType).HasColumnName("entity_type").HasMaxLength(50).IsRequired();
            entity.Property(e => e.BatchNumber).HasColumnName("batch_number");
            entity.Property(e => e.RecordCount).HasColumnName("record_count");
            entity.Property(e => e.Status).HasColumnName("status").HasConversion<string>();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ProcessedAt).HasColumnName("processed_at");

            entity.HasIndex(e => new { e.MigrationId, e.EntityType });
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.MdpClientId);

            entity.Ignore(e => e.Records);
        });

        // ── migration_records ─────────────────────────────────────────────────
        modelBuilder.Entity<MigrationRecord>(entity =>
        {
            entity.HasKey(e => e.RecordId);
            entity.ToTable("migration_records", "datahub");

            entity.Property(e => e.RecordId).HasColumnName("record_id");
            entity.Property(e => e.MigrationId).HasColumnName("migration_id");
            entity.Property(e => e.MdpClientId).HasColumnName("mdp_client_id");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.EntityType).HasColumnName("entity_type").HasMaxLength(50).IsRequired();
            entity.Property(e => e.ExternalId).HasColumnName("external_id").HasMaxLength(255).IsRequired();
            entity.Property(e => e.DataHubId).HasColumnName("datahub_id").HasMaxLength(255);
            entity.Property(e => e.RawData)
                .HasColumnName("raw_data")
                .HasColumnType("longtext")
                .HasConversion(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<object>(v, (JsonSerializerOptions?)null));
            entity.Property(e => e.Status).HasColumnName("status").HasConversion<string>();
            entity.Property(e => e.ErrorMessage).HasColumnName("error_message");
            entity.Property(e => e.RetryCount).HasColumnName("retry_count");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ProcessedAt).HasColumnName("processed_at");

            entity.HasIndex(e => new { e.MigrationId, e.Status });
            entity.HasIndex(e => new { e.BatchId, e.Status });
            entity.HasIndex(e => new { e.EntityType, e.ExternalId });
            entity.HasIndex(e => e.MdpClientId);
        });

        // ── DHB_Map_Person_Entity ─────────────────────────────────────────────
        modelBuilder.Entity<PersonDataHubIdMapping>(entity =>
        {
            // DB PK is (MDPClientID, ExternalKey, EntityName) — must match ON DUPLICATE KEY UPDATE in raw SQL.
            entity.HasKey(e => new { e.MdpClientId, e.ExternalKey, e.EntityName });
            entity.ToTable("DHB_Map_Person_Entity", "datahub");

            entity.Property(e => e.ProductId).HasColumnName("ProductId");
            entity.Property(e => e.MdpClientId).HasColumnName("MDPClientID").IsRequired();
            entity.Property(e => e.ExternalKey).HasColumnName("ExternalKey").HasMaxLength(100).IsRequired();
            entity.Property(e => e.EntityName).HasColumnName("EntityName").HasMaxLength(200).IsRequired()
                  .HasDefaultValue(EntityTypeConstants.Person);
            entity.Property(e => e.DataHubId).HasColumnName("DataHubID");
            entity.Property(e => e.FirstName).HasColumnName("FirstName").HasMaxLength(255);
            entity.Property(e => e.LastName).HasColumnName("LastName").HasMaxLength(255);
            entity.Property(e => e.Email).HasColumnName("Email").HasMaxLength(255);
            entity.Property(e => e.IsDuplicate).HasColumnName("IsDuplicate").IsRequired().HasDefaultValue(false);
            entity.Property(e => e.RetryCount).HasColumnName("RetryCount").IsRequired().HasDefaultValue(0);
            entity.Property(e => e.CreatedOn).HasColumnName("CreatedOn").IsRequired();

            entity.HasIndex(e => e.Email)
                  .HasDatabaseName("IX_DHB_Map_Person_Entity_Email");
        });

        // ── bulk_migration_runs ───────────────────────────────────────────────
        modelBuilder.Entity<BulkMigrationRun>(entity =>
        {
            entity.HasKey(e => e.BulkRunId);
            entity.ToTable("bulk_migration_runs", "datahub");

            entity.Property(e => e.BulkRunId).HasColumnName("bulk_run_id");
            entity.Property(e => e.CurrentPhase).HasColumnName("current_phase");
            entity.Property(e => e.Status).HasColumnName("status").HasConversion<string>();
            entity.Property(e => e.ClientIds).HasColumnName("client_ids")
                .HasConversion(
                    v => string.Join(',', v),
                    v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList())
                .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<string>>(
                    (a, b) => a != null && b != null && a.SequenceEqual(b),
                    v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())),
                    v => v.ToList()));
            entity.Property(e => e.FilterStartDate).HasColumnName("filter_start_date");
            entity.Property(e => e.FilterEndDate).HasColumnName("filter_end_date");
            entity.Property(e => e.Phase1JobCount).HasColumnName("phase1_job_count");
            entity.Property(e => e.Phase2JobCount).HasColumnName("phase2_job_count");
            entity.Property(e => e.Phase3JobCount).HasColumnName("phase3_job_count");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.Property(e => e.CompletedAt).HasColumnName("completed_at");

            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.CreatedAt);
        });
    }
}

/// <summary>Ensures DateTime values round-trip as UTC.</summary>
public class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeConverter() : base(
        v => v.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(v, DateTimeKind.Utc)
            : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
    {
    }
}

/// <summary>Ensures nullable DateTime values round-trip as UTC.</summary>
public class UtcNullableDateTimeConverter : ValueConverter<DateTime?, DateTime?>
{
    public UtcNullableDateTimeConverter() : base(
        v => v.HasValue
            ? (v.Value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc)
                : v.Value.ToUniversalTime())
            : v,
        v => v.HasValue
            ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc)
            : v)
    {
    }
}
