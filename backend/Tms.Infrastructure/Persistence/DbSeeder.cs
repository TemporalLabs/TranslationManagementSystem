using Microsoft.EntityFrameworkCore;
using Tms.Domain.Entities;

namespace Tms.Infrastructure.Persistence;

public static class DbSeeder
{
    public static async Task SeedAsync(TmsDbContext dbContext)
    {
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
