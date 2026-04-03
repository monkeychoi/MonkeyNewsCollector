using MonkeyNewsCollector.Domain.Enums;

namespace MonkeyNewsCollector.Contracts;

public sealed class ProviderQuery
{
    public long CompanyProviderMappingId { get; init; }
    public long CompanyId { get; init; }
    public string CompanyName { get; init; } = string.Empty;
    public string? CompanyCode { get; init; }
    public int ProviderId { get; init; }
    public string ProviderName { get; init; } = string.Empty;
    public ProviderType ProviderType { get; init; }
    public RssCollectionMode RssCollectionMode { get; init; } = RssCollectionMode.Search;
    public string QueryText { get; init; } = string.Empty;
    public string? ProviderConfigJson { get; init; }
    public IReadOnlyCollection<string> Keywords { get; init; } = Array.Empty<string>();
    public string TargetLabel { get; init; } = string.Empty;
    public int MaxArticles { get; init; }
}

public sealed class ProviderArticleDto
{
    public string? ExternalArticleId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? Summary { get; init; }
    public DateTime? PublishedAtUtc { get; init; }
    public string? SourceName { get; init; }
    public string? Author { get; init; }
    public string? ContentSnippet { get; init; }
    public string? RawPayload { get; init; }
}

public sealed class ProviderFetchResult
{
    public IReadOnlyCollection<ProviderArticleDto> Articles { get; init; } = Array.Empty<ProviderArticleDto>();
}

public sealed class TelegramMessage
{
    public string ChatId { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string ParseMode { get; init; } = "HTML";
}
