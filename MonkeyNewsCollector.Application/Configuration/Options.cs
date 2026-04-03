namespace MonkeyNewsCollector.Application.Configuration;

public sealed class WorkerOptions
{
    public const string SectionName = "Worker";
    public int IntervalSeconds { get; init; } = 300;
    public bool RunOnStartup { get; init; } = true;
    public string LockName { get; init; } = "MonkeyNewsCollector:Worker:Collect";
    public int LockTimeoutSeconds { get; init; } = 5;
}

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";
    public int CommandTimeoutSeconds { get; init; } = 30;
}

public sealed class CollectionOptions
{
    public const string SectionName = "Collection";
    public int MaxArticlesPerProvider { get; init; } = 25;
    public int TitleDuplicateLookbackDays { get; init; } = 7;
    public bool StoreRawPayload { get; init; } = true;
}

public sealed class TelegramOptions
{
    public const string SectionName = "Telegram";
    public string BotToken { get; init; } = string.Empty;
    public string ChatId { get; init; } = string.Empty;
    public bool SendEnabled { get; init; }
    public int SendIntervalSeconds { get; init; } = 1;
    public int ImmediateArticleThreshold { get; init; } = 3;
    public int DigestLinkCount { get; init; } = 3;
    public int TitleMaxLength { get; init; } = 120;
}
