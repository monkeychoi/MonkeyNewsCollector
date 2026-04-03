CREATE TABLE dbo.Companies
(
    CompanyId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Code NVARCHAR(50) NULL,
    Name NVARCHAR(200) NOT NULL,
    IsActive BIT NOT NULL CONSTRAINT DF_Companies_IsActive DEFAULT (1),
    CreatedAtUtc DATETIME2 NOT NULL CONSTRAINT DF_Companies_CreatedAtUtc DEFAULT (SYSUTCDATETIME()),
    UpdatedAtUtc DATETIME2 NOT NULL CONSTRAINT DF_Companies_UpdatedAtUtc DEFAULT (SYSUTCDATETIME())
);
GO

CREATE TABLE dbo.CompanyKeywords
(
    KeywordId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    CompanyId BIGINT NOT NULL,
    Keyword NVARCHAR(200) NOT NULL,
    KeywordType NVARCHAR(50) NOT NULL,
    IsActive BIT NOT NULL CONSTRAINT DF_CompanyKeywords_IsActive DEFAULT (1),
    CreatedAtUtc DATETIME2 NOT NULL CONSTRAINT DF_CompanyKeywords_CreatedAtUtc DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT FK_CompanyKeywords_Companies FOREIGN KEY (CompanyId) REFERENCES dbo.Companies (CompanyId)
);
GO

CREATE TABLE dbo.Providers
(
    ProviderId INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Name NVARCHAR(100) NOT NULL,
    ProviderType NVARCHAR(50) NOT NULL,
    BaseUrl NVARCHAR(500) NULL,
    IsActive BIT NOT NULL CONSTRAINT DF_Providers_IsActive DEFAULT (1),
    ConfigJson NVARCHAR(MAX) NULL,
    CreatedAtUtc DATETIME2 NOT NULL CONSTRAINT DF_Providers_CreatedAtUtc DEFAULT (SYSUTCDATETIME())
);
GO

CREATE TABLE dbo.CompanyProviderMappings
(
    CompanyProviderMappingId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    CompanyId BIGINT NOT NULL,
    ProviderId INT NOT NULL,
    Query NVARCHAR(500) NULL,
    IsActive BIT NOT NULL CONSTRAINT DF_CompanyProviderMappings_IsActive DEFAULT (1),
    CreatedAtUtc DATETIME2 NOT NULL CONSTRAINT DF_CompanyProviderMappings_CreatedAtUtc DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT FK_CompanyProviderMappings_Companies FOREIGN KEY (CompanyId) REFERENCES dbo.Companies (CompanyId),
    CONSTRAINT FK_CompanyProviderMappings_Providers FOREIGN KEY (ProviderId) REFERENCES dbo.Providers (ProviderId)
);
GO

CREATE TABLE dbo.NewsArticles
(
    ArticleId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    CompanyId BIGINT NOT NULL,
    ProviderId INT NOT NULL,
    ExternalArticleId NVARCHAR(200) NULL,
    Title NVARCHAR(500) NOT NULL,
    NormalizedTitle NVARCHAR(500) NOT NULL,
    Url NVARCHAR(1000) NOT NULL,
    UrlHash CHAR(64) NOT NULL,
    Summary NVARCHAR(MAX) NULL,
    PublishedAtUtc DATETIME2 NULL,
    CollectedAtUtc DATETIME2 NOT NULL,
    SourceName NVARCHAR(200) NULL,
    Author NVARCHAR(200) NULL,
    ContentSnippet NVARCHAR(MAX) NULL,
    RawJson NVARCHAR(MAX) NULL,
    IsDeleted BIT NOT NULL CONSTRAINT DF_NewsArticles_IsDeleted DEFAULT (0),
    CONSTRAINT FK_NewsArticles_Companies FOREIGN KEY (CompanyId) REFERENCES dbo.Companies (CompanyId),
    CONSTRAINT FK_NewsArticles_Providers FOREIGN KEY (ProviderId) REFERENCES dbo.Providers (ProviderId)
);
GO

CREATE UNIQUE INDEX UX_NewsArticles_UrlHash ON dbo.NewsArticles (UrlHash);
GO

CREATE INDEX IX_NewsArticles_CompanyId_CollectedAtUtc ON dbo.NewsArticles (CompanyId, CollectedAtUtc DESC);
GO

CREATE INDEX IX_NewsArticles_CompanyId_NormalizedTitle ON dbo.NewsArticles (CompanyId, NormalizedTitle);
GO

CREATE TABLE dbo.TelegramNotifications
(
    TelegramNotificationId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    ArticleId BIGINT NOT NULL,
    ChatId NVARCHAR(100) NOT NULL,
    MessageText NVARCHAR(MAX) NOT NULL,
    SentAtUtc DATETIME2 NULL,
    Status NVARCHAR(50) NOT NULL,
    ErrorMessage NVARCHAR(2000) NULL,
    CreatedAtUtc DATETIME2 NOT NULL,
    CONSTRAINT FK_TelegramNotifications_NewsArticles FOREIGN KEY (ArticleId) REFERENCES dbo.NewsArticles (ArticleId)
);
GO

CREATE TABLE dbo.CollectionRuns
(
    CollectionRunId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    StartedAtUtc DATETIME2 NOT NULL,
    FinishedAtUtc DATETIME2 NULL,
    Status NVARCHAR(50) NOT NULL,
    TriggerType NVARCHAR(50) NOT NULL,
    MachineName NVARCHAR(100) NULL,
    Message NVARCHAR(2000) NULL,
    CreatedCount INT NOT NULL CONSTRAINT DF_CollectionRuns_CreatedCount DEFAULT (0),
    DuplicateCount INT NOT NULL CONSTRAINT DF_CollectionRuns_DuplicateCount DEFAULT (0),
    ErrorCount INT NOT NULL CONSTRAINT DF_CollectionRuns_ErrorCount DEFAULT (0)
);
GO

CREATE TABLE dbo.CollectionRunItems
(
    CollectionRunItemId BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    CollectionRunId BIGINT NOT NULL,
    CompanyId BIGINT NOT NULL,
    ProviderId INT NOT NULL,
    Keyword NVARCHAR(200) NOT NULL,
    Status NVARCHAR(50) NOT NULL,
    FetchedCount INT NOT NULL CONSTRAINT DF_CollectionRunItems_FetchedCount DEFAULT (0),
    CreatedCount INT NOT NULL CONSTRAINT DF_CollectionRunItems_CreatedCount DEFAULT (0),
    DuplicateCount INT NOT NULL CONSTRAINT DF_CollectionRunItems_DuplicateCount DEFAULT (0),
    ErrorMessage NVARCHAR(2000) NULL,
    StartedAtUtc DATETIME2 NOT NULL,
    FinishedAtUtc DATETIME2 NULL,
    CONSTRAINT FK_CollectionRunItems_CollectionRuns FOREIGN KEY (CollectionRunId) REFERENCES dbo.CollectionRuns (CollectionRunId),
    CONSTRAINT FK_CollectionRunItems_Companies FOREIGN KEY (CompanyId) REFERENCES dbo.Companies (CompanyId),
    CONSTRAINT FK_CollectionRunItems_Providers FOREIGN KEY (ProviderId) REFERENCES dbo.Providers (ProviderId)
);
GO
