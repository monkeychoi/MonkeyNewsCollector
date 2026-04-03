using MonkeyNewsCollector.Contracts;
using MonkeyNewsCollector.Domain.Entities;
using MonkeyNewsCollector.Domain.Enums;

namespace MonkeyNewsCollector.Application.Abstractions;

public interface IClock
{
    DateTime UtcNow { get; }
}

public interface ICompanyRepository
{
    Task<IReadOnlyCollection<CollectionTarget>> GetActiveCollectionTargetsAsync(CancellationToken cancellationToken);
}

public interface INewsArticleRepository
{
    Task<bool> ExistsByUrlHashAsync(string urlHash, CancellationToken cancellationToken);
    Task<bool> ExistsByNormalizedTitleAsync(long companyId, string normalizedTitle, DateTime lookbackFromUtc, CancellationToken cancellationToken);
    Task<long> InsertAsync(NewsArticle article, CancellationToken cancellationToken);
}

public interface ICollectionRunRepository
{
    Task<long> StartRunAsync(string triggerType, string? machineName, CancellationToken cancellationToken);
    Task CompleteRunAsync(long collectionRunId, string status, int createdCount, int duplicateCount, int errorCount, string? message, CancellationToken cancellationToken);
    Task AddRunItemAsync(long collectionRunId, long companyId, int providerId, string keyword, string status, int fetchedCount, int createdCount, int duplicateCount, string? errorMessage, DateTime startedAtUtc, DateTime finishedAtUtc, CancellationToken cancellationToken);
}

public interface INewsProvider
{
    ProviderType ProviderType { get; }
    Task<ProviderFetchResult> FetchAsync(ProviderQuery query, CancellationToken cancellationToken);
}

public interface INewsProviderFactory
{
    INewsProvider GetRequired(ProviderType providerType);
}

public interface ITelegramNotifier
{
    Task SendAsync(TelegramMessage message, CancellationToken cancellationToken);
}

public interface IExecutionLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(string lockName, TimeSpan timeout, CancellationToken cancellationToken);
}

public interface IDuplicateDetector
{
    Task<bool> IsDuplicateAsync(long companyId, ProviderArticleDto article, DateTime lookbackFromUtc, CancellationToken cancellationToken);
}

public interface INotificationQueue
{
    ValueTask EnqueueAsync(NotificationBatch batch, CancellationToken cancellationToken);
    ValueTask<NotificationBatch> DequeueAsync(CancellationToken cancellationToken);
}

public interface INewsQueryService
{
    Task<IReadOnlyCollection<CompanyLookupItem>> GetCompaniesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyCollection<NewsArticleListItem>> SearchArticlesAsync(NewsSearchCriteria criteria, CancellationToken cancellationToken);
}

public sealed class NotificationBatch
{
    public required string ChatId { get; init; }
    public required string MessageText { get; init; }
    public string ParseMode { get; init; } = "HTML";
    public required IReadOnlyCollection<long> ArticleIds { get; init; }
}

public sealed class CompanyLookupItem
{
    public long CompanyId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Code { get; init; }
    public string DisplayName => string.IsNullOrWhiteSpace(Code) ? Name : $"{Name} ({Code})";
}

public sealed class NewsSearchCriteria
{
    public long? CompanyId { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtcExclusive { get; init; }
    public string? TitleKeyword { get; init; }
    public int Limit { get; init; } = 200;
}

public sealed class NewsArticleListItem
{
    public long ArticleId { get; init; }
    public long CompanyId { get; init; }
    public string CompanyName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string ProviderName { get; init; } = string.Empty;
    public string? SourceName { get; init; }
    public DateTime? PublishedAtUtc { get; init; }
    public DateTime CollectedAtUtc { get; init; }
}
