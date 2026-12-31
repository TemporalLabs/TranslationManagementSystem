using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;

namespace Tms.Infrastructure.Persistence;

public sealed class TmsDbContext : DbContext
{
    public TmsDbContext(DbContextOptions<TmsDbContext> options)
        : base(options)
    {
    }

    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectAutomationSettings> ProjectAutomationSettings => Set<ProjectAutomationSettings>();
    public DbSet<ProjectLanguage> ProjectLanguages => Set<ProjectLanguage>();
    public DbSet<Language> Languages => Set<Language>();
    public DbSet<Translation> Translations => Set<Translation>();
    public DbSet<TranslationHistory> TranslationHistory => Set<TranslationHistory>();
    public DbSet<GlossaryTerm> GlossaryTerms => Set<GlossaryTerm>();
    public DbSet<KeyNote> KeyNotes => Set<KeyNote>();
    public DbSet<TranslationJob> TranslationJobs => Set<TranslationJob>();
    public DbSet<TranslationUsage> TranslationUsages => Set<TranslationUsage>();
    public DbSet<TranslationUsageEvent> TranslationUsageEvents => Set<TranslationUsageEvent>();
    public DbSet<SchedulerHeartbeat> SchedulerHeartbeats => Set<SchedulerHeartbeat>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Project>(entity =>
        {
            entity.ToTable("Projects");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ApiKeyHash).HasMaxLength(512).IsRequired();
            entity.Property(x => x.DefaultLanguageCode).HasMaxLength(10).IsRequired();
            entity.Property(x => x.CreatedAtUtc).IsRequired();
        });

        modelBuilder.Entity<ProjectAutomationSettings>(entity =>
        {
            entity.ToTable("ProjectAutomationSettings");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ProjectId).IsRequired();
            entity.Property(x => x.AutoTranslateEnabled).IsRequired();
            entity.Property(x => x.ScheduleMinutes).IsRequired();
            entity.Property(x => x.MaxRequestsPerRun).IsRequired();
            entity.Property(x => x.LastRunAtUtc);
            entity.Property(x => x.NextRunAtUtc);

            entity.HasOne<Project>()
                .WithMany()
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => x.ProjectId).IsUnique();
        });

        modelBuilder.Entity<ProjectLanguage>(entity =>
        {
            entity.ToTable("ProjectLanguages");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ProjectId).IsRequired();
            entity.Property(x => x.LanguageCode).HasMaxLength(10).IsRequired();
            entity.Property(x => x.CreatedAtUtc).IsRequired();

            entity.HasOne<Project>()
                .WithMany()
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.ProjectId, x.LanguageCode }).IsUnique();
        });

        modelBuilder.Entity<Language>(entity =>
        {
            entity.ToTable("Languages");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Code).HasMaxLength(10).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
            entity.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<Translation>(entity =>
        {
            entity.ToTable("Translations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(300).IsRequired();
            entity.Property(x => x.LanguageCode).HasMaxLength(10).IsRequired();
            entity.Property(x => x.Value).HasMaxLength(4000).IsRequired();
            entity.Property(x => x.UpdatedAtUtc).IsRequired();
            entity.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20).HasDefaultValue(TranslationOrigin.Unknown);
            entity.Property(x => x.SourceHash).HasMaxLength(64);
            entity.Property(x => x.IssueCode).HasMaxLength(30);
            entity.Property(x => x.IssueNote).HasMaxLength(500);
            entity.Property(x => x.Suggestion).HasColumnType("text");

            entity.HasOne(x => x.Project)
                .WithMany(x => x.Translations)
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.ProjectId, x.Key, x.LanguageCode }).IsUnique();
            entity.HasIndex(x => new { x.ProjectId, x.LanguageCode });
        });

        modelBuilder.Entity<TranslationHistory>(entity =>
        {
            entity.ToTable("TranslationHistory");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(300).IsRequired();
            entity.Property(x => x.LanguageCode).HasMaxLength(10).IsRequired();
            entity.Property(x => x.OldValue).HasMaxLength(4000);
            entity.Property(x => x.OldOrigin).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.OldSourceHash).HasMaxLength(64);
            entity.Property(x => x.NewValue).HasMaxLength(4000);
            entity.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.CreatedAtUtc).IsRequired();

            entity.HasOne<Project>()
                .WithMany()
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.ProjectId, x.BatchId });
            entity.HasIndex(x => new { x.ProjectId, x.Key, x.LanguageCode });
        });

        modelBuilder.Entity<GlossaryTerm>(entity =>
        {
            entity.ToTable("GlossaryTerms");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Term).HasMaxLength(200).IsRequired();
            entity.Property(x => x.LanguageCode).HasMaxLength(10).IsRequired();
            entity.Property(x => x.Translation).HasMaxLength(200).IsRequired();

            entity.HasOne<Project>()
                .WithMany()
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.ProjectId, x.Term, x.LanguageCode }).IsUnique();
        });

        modelBuilder.Entity<KeyNote>(entity =>
        {
            entity.ToTable("KeyNotes");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Key).HasMaxLength(300).IsRequired();
            entity.Property(x => x.Note).HasMaxLength(500).IsRequired();

            entity.HasOne<Project>()
                .WithMany()
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.ProjectId, x.Key }).IsUnique();
        });

        modelBuilder.Entity<TranslationJob>(entity =>
        {
            entity.ToTable("TranslationJobs");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.BaseLanguageCode).HasMaxLength(10).IsRequired();
            entity.Property(x => x.TargetLanguagesJson).HasColumnType("longtext").IsRequired();
            entity.Property(x => x.TextsJson).HasColumnType("longtext").IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.FailedChunksJson).HasColumnType("longtext").IsRequired();
            entity.Property(x => x.ErrorMessage).HasMaxLength(2000);
            entity.Property(x => x.CreatedAtUtc).IsRequired();
            entity.Property(x => x.UpdatedAtUtc).IsRequired();

            entity.HasOne(x => x.Project)
                .WithMany(x => x.TranslationJobs)
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.Status, x.CreatedAtUtc });
            entity.HasIndex(x => x.ProjectId);
        });

        modelBuilder.Entity<TranslationUsage>(entity =>
        {
            entity.ToTable("TranslationUsage");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DateUtc).HasColumnType("date").IsRequired();
            entity.Property(x => x.TokensUsed).IsRequired();
            entity.Property(x => x.RequestCount).IsRequired();
            entity.HasIndex(x => x.DateUtc).IsUnique();
        });

        modelBuilder.Entity<TranslationUsageEvent>(entity =>
        {
            entity.ToTable("TranslationUsageEvents");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CreatedAtUtc).IsRequired();
            entity.Property(x => x.TokensUsed).IsRequired();
            entity.Property(x => x.RequestCount).IsRequired();
            entity.HasIndex(x => x.CreatedAtUtc);
        });

        modelBuilder.Entity<SchedulerHeartbeat>(entity =>
        {
            entity.ToTable("SchedulerHeartbeats");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Worker).HasMaxLength(50).IsRequired();
            entity.Property(x => x.BeatAtUtc).IsRequired();
            entity.Property(x => x.ProcessStartedAtUtc).IsRequired();
            entity.Property(x => x.InstanceId).HasMaxLength(36).IsRequired();
            entity.HasIndex(x => new { x.Worker, x.BeatAtUtc });
        });

        modelBuilder.Entity<Language>().HasData(
            new Language { Id = 1, Code = "en", Name = "English" },
            new Language { Id = 2, Code = "fr", Name = "French" },
            new Language { Id = 3, Code = "de", Name = "German" }
        );

        base.OnModelCreating(modelBuilder);
    }
}
