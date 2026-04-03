namespace MonkeyNewsCollector.Domain.Entities;

public sealed class Company
{
    public long CompanyId { get; init; }
    public string? Code { get; init; }
    public string Name { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed class CompanyKeyword
{
    public long KeywordId { get; init; }
    public long CompanyId { get; init; }
    public string Keyword { get; init; } = string.Empty;
    public string KeywordType { get; init; } = "Primary";
    public bool IsActive { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public sealed class ProviderDefinition
{
    public int ProviderId { get; init; }
    public string Name { get; init; } = string.Empty;
    public MonkeyNewsCollector.Domain.Enums.ProviderType ProviderType { get; init; }
    public string? BaseUrl { get; init; }
    public bool IsActive { get; init; }
}

public sealed class CollectionTarget
{
    public long CompanyProviderMappingId { get; init; }
    public long CompanyId { get; init; }
    public string CompanyName { get; init; } = string.Empty;
    public string? CompanyCode { get; init; }
    public int ProviderId { get; init; }
    public string ProviderName { get; init; } = string.Empty;
    public MonkeyNewsCollector.Domain.Enums.ProviderType ProviderType { get; init; }
    public MonkeyNewsCollector.Domain.Enums.RssCollectionMode RssCollectionMode { get; init; } = MonkeyNewsCollector.Domain.Enums.RssCollectionMode.Search;
    public string Query { get; init; } = string.Empty;
    public string? ProviderConfigJson { get; init; }
    public IReadOnlyCollection<string> Keywords { get; init; } = Array.Empty<string>();
    public string TargetLabel { get; init; } = string.Empty;
}

public sealed class NewsArticle
{
    public long ArticleId { get; init; }
    public long CompanyId { get; init; }
    public int ProviderId { get; init; }
    public string? ExternalArticleId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string NormalizedTitle { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string UrlHash { get; init; } = string.Empty;
    public string? Summary { get; init; }
    public DateTime? PublishedAtUtc { get; init; }
    public DateTime CollectedAtUtc { get; init; }
    public string? SourceName { get; init; }
    public string? Author { get; init; }
    public string? ContentSnippet { get; init; }
    public string? RawJson { get; init; }
}
