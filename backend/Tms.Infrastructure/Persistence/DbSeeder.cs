using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;

namespace Tms.Infrastructure.Persistence;

public static class DbSeeder
{
    public static async Task SeedAsync(TmsDbContext dbContext)
    {
        await EnsureTranslationColumnsAsync(dbContext);
        await EnsureTranslationHistoryTableAsync(dbContext);
        await EnsureTranslationHintTablesAsync(dbContext);
        await EnsureProjectLanguagesTableAsync(dbContext);
        await EnsureProjectAutomationSettingsTableAsync(dbContext);
        await EnsureTranslationUsageTableAsync(dbContext);
        await EnsureTranslationJobsTableAsync(dbContext);
        await EnsureSchedulerHeartbeatsTableAsync(dbContext);

        if (await dbContext.Projects.AnyAsync())
        {
            return;
        }

        var sampleProject = new Project
        {
            Id = Guid.Parse("3d6ab3f7-b504-493b-8cb4-f6c75116b475"),
            Name = "Sample Project",
            DefaultLanguageCode = "en",
            ApiKeyHash = BCrypt.Net.BCrypt.HashPassword("sample-project-api-key"),
            CreatedAtUtc = DateTime.UtcNow
        };

        dbContext.Projects.Add(sampleProject);

        dbContext.Translations.AddRange(
            new Translation
            {
                ProjectId = sampleProject.Id,
                Key = "app.title",
                LanguageCode = "en",
                Value = "Translation Management System",
                UpdatedAtUtc = DateTime.UtcNow
            },
            new Translation
            {
                ProjectId = sampleProject.Id,
                Key = "app.title",
                LanguageCode = "fr",
                Value = "Systeme de gestion des traductions",
                UpdatedAtUtc = DateTime.UtcNow
            }
        );

        await dbContext.SaveChangesAsync();
    }

    private static async Task EnsureTranslationColumnsAsync(TmsDbContext dbContext)
    {
        await EnsureColumnAsync(dbContext, "Translations", "Origin", "VARCHAR(20) NOT NULL DEFAULT 'Unknown'");
        await EnsureColumnAsync(dbContext, "Translations", "SourceHash", "VARCHAR(64) NULL");
        await EnsureColumnAsync(dbContext, "Translations", "IssueCode", "VARCHAR(30) NULL");
        await EnsureColumnAsync(dbContext, "Translations", "IssueNote", "VARCHAR(500) NULL");
        await EnsureColumnAsync(dbContext, "Translations", "Suggestion", "TEXT NULL");
        await EnsureColumnAsync(dbContext, "Translations", "CheckedAtUtc", "DATETIME(6) NULL");
    }

    /// <summary>
    /// Adds a column to a table that already exists. New columns must be nullable or have a default,
    /// so that the previous release still works on the upgraded database.
    /// </summary>
    private static async Task EnsureColumnAsync(TmsDbContext dbContext, string table, string column, string definition)
    {
        // LOWER: MySQL on Windows stores table names in lowercase.
        var existing = await dbContext.Database
            .SqlQuery<long>($"""
                SELECT COUNT(*) AS `Value` FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND LOWER(TABLE_NAME) = LOWER({table}) AND LOWER(COLUMN_NAME) = LOWER({column})
                """)
            .ToListAsync();

        if (existing[0] == 0)
        {
#pragma warning disable EF1002 // Identifiers cannot be parameters. All callers pass constants.
            await dbContext.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition}");
#pragma warning restore EF1002
        }
    }

    private static async Task EnsureTranslationHintTablesAsync(TmsDbContext dbContext)
    {
        const string glossarySql = """
            CREATE TABLE IF NOT EXISTS `GlossaryTerms` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `ProjectId` CHAR(36) NOT NULL,
                `Term` VARCHAR(200) NOT NULL,
                `LanguageCode` VARCHAR(10) NOT NULL,
                `Translation` VARCHAR(200) NOT NULL,
                PRIMARY KEY (`Id`),
                CONSTRAINT `FK_GlossaryTerms_Projects_ProjectId`
                    FOREIGN KEY (`ProjectId`) REFERENCES `Projects`(`Id`)
                    ON DELETE CASCADE,
                UNIQUE KEY `UX_GlossaryTerms_ProjectId_Term_LanguageCode` (`ProjectId`, `Term`, `LanguageCode`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(glossarySql);

        const string notesSql = """
            CREATE TABLE IF NOT EXISTS `KeyNotes` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `ProjectId` CHAR(36) NOT NULL,
                `Key` VARCHAR(300) NOT NULL,
                `Note` VARCHAR(500) NOT NULL,
                PRIMARY KEY (`Id`),
                CONSTRAINT `FK_KeyNotes_Projects_ProjectId`
                    FOREIGN KEY (`ProjectId`) REFERENCES `Projects`(`Id`)
                    ON DELETE CASCADE,
                UNIQUE KEY `UX_KeyNotes_ProjectId_Key` (`ProjectId`, `Key`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(notesSql);
    }

    private static async Task EnsureTranslationHistoryTableAsync(TmsDbContext dbContext)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS `TranslationHistory` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `ProjectId` CHAR(36) NOT NULL,
                `BatchId` CHAR(36) NOT NULL,
                `Key` VARCHAR(300) NOT NULL,
                `LanguageCode` VARCHAR(10) NOT NULL,
                `OldValue` VARCHAR(4000) NULL,
                `OldOrigin` VARCHAR(20) NOT NULL,
                `OldSourceHash` VARCHAR(64) NULL,
                `NewValue` VARCHAR(4000) NULL,
                `Origin` VARCHAR(20) NOT NULL,
                `IsUndo` TINYINT(1) NOT NULL,
                `CreatedAtUtc` DATETIME(6) NOT NULL,
                PRIMARY KEY (`Id`),
                CONSTRAINT `FK_TranslationHistory_Projects_ProjectId`
                    FOREIGN KEY (`ProjectId`) REFERENCES `Projects`(`Id`)
                    ON DELETE CASCADE,
                KEY `IX_TranslationHistory_ProjectId_BatchId` (`ProjectId`, `BatchId`),
                KEY `IX_TranslationHistory_ProjectId_Key_LanguageCode` (`ProjectId`, `Key`, `LanguageCode`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task EnsureTranslationUsageTableAsync(TmsDbContext dbContext)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS `TranslationUsage` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `DateUtc` DATE NOT NULL,
                `TokensUsed` INT NOT NULL,
                `RequestCount` INT NOT NULL,
                PRIMARY KEY (`Id`),
                UNIQUE KEY `IX_TranslationUsage_DateUtc` (`DateUtc`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(sql);

        const string usageEventSql = """
            CREATE TABLE IF NOT EXISTS `TranslationUsageEvents` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `CreatedAtUtc` DATETIME(6) NOT NULL,
                `TokensUsed` INT NOT NULL,
                `RequestCount` INT NOT NULL,
                PRIMARY KEY (`Id`),
                KEY `IX_TranslationUsageEvents_CreatedAtUtc` (`CreatedAtUtc`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(usageEventSql);
    }

    private static async Task EnsureProjectLanguagesTableAsync(TmsDbContext dbContext)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS `ProjectLanguages` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `ProjectId` CHAR(36) NOT NULL,
                `LanguageCode` VARCHAR(10) NOT NULL,
                `CreatedAtUtc` DATETIME(6) NOT NULL,
                PRIMARY KEY (`Id`),
                UNIQUE KEY `UX_ProjectLanguages_ProjectId_LanguageCode` (`ProjectId`, `LanguageCode`),
                CONSTRAINT `FK_ProjectLanguages_Projects_ProjectId`
                    FOREIGN KEY (`ProjectId`) REFERENCES `Projects`(`Id`)
                    ON DELETE CASCADE
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task EnsureTranslationJobsTableAsync(TmsDbContext dbContext)
    {
        const string jobsSql = """
            CREATE TABLE IF NOT EXISTS `TranslationJobs` (
                `Id` CHAR(36) NOT NULL,
                `ProjectId` CHAR(36) NOT NULL,
                `BaseLanguageCode` VARCHAR(10) NOT NULL,
                `TargetLanguagesJson` LONGTEXT NOT NULL,
                `TextsJson` LONGTEXT NOT NULL,
                `Status` VARCHAR(20) NOT NULL,
                `TotalKeys` INT NOT NULL,
                `TotalChunks` INT NOT NULL,
                `ProcessedChunks` INT NOT NULL,
                `Inserted` INT NOT NULL,
                `Updated` INT NOT NULL,
                `Skipped` INT NOT NULL,
                `TokensUsed` INT NOT NULL,
                `RequestCount` INT NOT NULL,
                `FailedChunksJson` LONGTEXT NOT NULL,
                `ErrorMessage` VARCHAR(2000) NULL,
                `CreatedAtUtc` DATETIME(6) NOT NULL,
                `UpdatedAtUtc` DATETIME(6) NOT NULL,
                `StartedAtUtc` DATETIME(6) NULL,
                `CompletedAtUtc` DATETIME(6) NULL,
                PRIMARY KEY (`Id`),
                CONSTRAINT `FK_TranslationJobs_Projects_ProjectId`
                    FOREIGN KEY (`ProjectId`) REFERENCES `Projects`(`Id`)
                    ON DELETE CASCADE,
                KEY `IX_TranslationJobs_Status_CreatedAtUtc` (`Status`, `CreatedAtUtc`),
                KEY `IX_TranslationJobs_ProjectId` (`ProjectId`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(jobsSql);
    }

    private static async Task EnsureSchedulerHeartbeatsTableAsync(TmsDbContext dbContext)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS `SchedulerHeartbeats` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `Worker` VARCHAR(50) NOT NULL,
                `BeatAtUtc` DATETIME(6) NOT NULL,
                `ProcessStartedAtUtc` DATETIME(6) NOT NULL,
                `InstanceId` VARCHAR(36) NOT NULL,
                PRIMARY KEY (`Id`),
                KEY `IX_SchedulerHeartbeats_Worker_BeatAtUtc` (`Worker`, `BeatAtUtc`)
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task EnsureProjectAutomationSettingsTableAsync(TmsDbContext dbContext)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS `ProjectAutomationSettings` (
                `Id` BIGINT NOT NULL AUTO_INCREMENT,
                `ProjectId` CHAR(36) NOT NULL,
                `AutoTranslateEnabled` TINYINT(1) NOT NULL,
                `ScheduleMinutes` INT NOT NULL,
                `MaxRequestsPerRun` INT NOT NULL,
                `LastRunAtUtc` DATETIME(6) NULL,
                `NextRunAtUtc` DATETIME(6) NULL,
                PRIMARY KEY (`Id`),
                UNIQUE KEY `UX_ProjectAutomationSettings_ProjectId` (`ProjectId`),
                CONSTRAINT `FK_ProjectAutomationSettings_Projects_ProjectId`
                    FOREIGN KEY (`ProjectId`) REFERENCES `Projects`(`Id`)
                    ON DELETE CASCADE
            ) ENGINE=InnoDB;
            """;

        await dbContext.Database.ExecuteSqlRawAsync(sql);
    }
}
