namespace MonkeyNewsCollector.Viewer.Models;

public sealed class ArticleRow
{
    public long ArticleId { get; init; }
    public string CompanyName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string ProviderName { get; init; } = string.Empty;
    public string? SourceName { get; init; }
    public DateTime? PublishedAtLocal { get; init; }
    public DateTime CollectedAtLocal { get; init; }
    public string PublishedAtDisplay => PublishedAtLocal?.ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty;
    public string CollectedAtDisplay => CollectedAtLocal.ToString("yyyy-MM-dd HH:mm:ss");
}

public sealed class CompanyOption
{
    public long? CompanyId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
}
