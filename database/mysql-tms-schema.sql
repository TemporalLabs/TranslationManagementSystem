CREATE DATABASE IF NOT EXISTS tms_db;
USE tms_db;

CREATE TABLE IF NOT EXISTS Projects (
    Id CHAR(36) NOT NULL,
    Name VARCHAR(200) NOT NULL,
    ApiKeyHash VARCHAR(512) NOT NULL,
    DefaultLanguageCode VARCHAR(10) NOT NULL,
    CreatedAtUtc DATETIME(6) NOT NULL,
    PRIMARY KEY (Id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS Languages (
    Id INT NOT NULL AUTO_INCREMENT,
    Code VARCHAR(10) NOT NULL,
    Name VARCHAR(100) NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE KEY UX_Languages_Code (Code)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS ProjectLanguages (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    ProjectId CHAR(36) NOT NULL,
    LanguageCode VARCHAR(10) NOT NULL,
    CreatedAtUtc DATETIME(6) NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE KEY UX_ProjectLanguages_ProjectId_LanguageCode (ProjectId, LanguageCode),
    CONSTRAINT FK_ProjectLanguages_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS ProjectAutomationSettings (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    ProjectId CHAR(36) NOT NULL,
    AutoTranslateEnabled TINYINT(1) NOT NULL,
    ScheduleMinutes INT NOT NULL,
    MaxRequestsPerRun INT NOT NULL,
    LastRunAtUtc DATETIME(6) NULL,
    NextRunAtUtc DATETIME(6) NULL,
    PRIMARY KEY (Id),
    UNIQUE KEY UX_ProjectAutomationSettings_ProjectId (ProjectId),
    CONSTRAINT FK_ProjectAutomationSettings_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS Translations (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    ProjectId CHAR(36) NOT NULL,
    `Key` VARCHAR(300) NOT NULL,
    LanguageCode VARCHAR(10) NOT NULL,
    Value VARCHAR(4000) NOT NULL,
    UpdatedAtUtc DATETIME(6) NOT NULL,
    Origin VARCHAR(20) NOT NULL DEFAULT 'Unknown',
    SourceHash VARCHAR(64) NULL,
    IssueCode VARCHAR(30) NULL,
    IssueNote VARCHAR(500) NULL,
    Suggestion TEXT NULL,
    CheckedAtUtc DATETIME(6) NULL,
    PRIMARY KEY (Id),
    CONSTRAINT FK_Translations_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE,
    UNIQUE KEY UX_Translations_ProjectId_Key_LanguageCode (ProjectId, `Key`, LanguageCode),
    KEY IX_Translations_ProjectId_LanguageCode (ProjectId, LanguageCode)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS TranslationHistory (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    ProjectId CHAR(36) NOT NULL,
    BatchId CHAR(36) NOT NULL,
    `Key` VARCHAR(300) NOT NULL,
    LanguageCode VARCHAR(10) NOT NULL,
    OldValue VARCHAR(4000) NULL,
    OldOrigin VARCHAR(20) NOT NULL,
    OldSourceHash VARCHAR(64) NULL,
    NewValue VARCHAR(4000) NULL,
    Origin VARCHAR(20) NOT NULL,
    IsUndo TINYINT(1) NOT NULL,
    CreatedAtUtc DATETIME(6) NOT NULL,
    PRIMARY KEY (Id),
    CONSTRAINT FK_TranslationHistory_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE,
    KEY IX_TranslationHistory_ProjectId_BatchId (ProjectId, BatchId),
    KEY IX_TranslationHistory_ProjectId_Key_LanguageCode (ProjectId, `Key`, LanguageCode)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS GlossaryTerms (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    ProjectId CHAR(36) NOT NULL,
    Term VARCHAR(200) NOT NULL,
    LanguageCode VARCHAR(10) NOT NULL,
    Translation VARCHAR(200) NOT NULL,
    PRIMARY KEY (Id),
    CONSTRAINT FK_GlossaryTerms_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE,
    UNIQUE KEY UX_GlossaryTerms_ProjectId_Term_LanguageCode (ProjectId, Term, LanguageCode)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS KeyNotes (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    ProjectId CHAR(36) NOT NULL,
    `Key` VARCHAR(300) NOT NULL,
    Note VARCHAR(500) NOT NULL,
    PRIMARY KEY (Id),
    CONSTRAINT FK_KeyNotes_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE,
    UNIQUE KEY UX_KeyNotes_ProjectId_Key (ProjectId, `Key`)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS TranslationJobs (
    Id CHAR(36) NOT NULL,
    ProjectId CHAR(36) NOT NULL,
    BaseLanguageCode VARCHAR(10) NOT NULL,
    TargetLanguagesJson LONGTEXT NOT NULL,
    TextsJson LONGTEXT NOT NULL,
    Status VARCHAR(20) NOT NULL,
    TotalKeys INT NOT NULL,
    TotalChunks INT NOT NULL,
    ProcessedChunks INT NOT NULL,
    Inserted INT NOT NULL,
    Updated INT NOT NULL,
    Skipped INT NOT NULL,
    TokensUsed INT NOT NULL,
    RequestCount INT NOT NULL,
    FailedChunksJson LONGTEXT NOT NULL,
    ErrorMessage VARCHAR(2000) NULL,
    CreatedAtUtc DATETIME(6) NOT NULL,
    UpdatedAtUtc DATETIME(6) NOT NULL,
    StartedAtUtc DATETIME(6) NULL,
    CompletedAtUtc DATETIME(6) NULL,
    PRIMARY KEY (Id),
    CONSTRAINT FK_TranslationJobs_Projects_ProjectId
        FOREIGN KEY (ProjectId) REFERENCES Projects(Id)
        ON DELETE CASCADE,
    KEY IX_TranslationJobs_Status_CreatedAtUtc (Status, CreatedAtUtc),
    KEY IX_TranslationJobs_ProjectId (ProjectId)
) ENGINE=InnoDB;

INSERT IGNORE INTO Languages (Id, Code, Name) VALUES
    (1, 'en', 'English'),
    (2, 'fr', 'French'),
    (3, 'de', 'German');
