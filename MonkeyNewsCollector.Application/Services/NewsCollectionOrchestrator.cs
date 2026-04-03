using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MonkeyNewsCollector.Application.Abstractions;
using MonkeyNewsCollector.Application.Configuration;
using MonkeyNewsCollector.Application.Utilities;
using MonkeyNewsCollector.Contracts;
using MonkeyNewsCollector.Domain.Entities;

namespace MonkeyNewsCollector.Application.Services;

public interface INewsCollectionOrchestrator
{
    Task RunOnceAsync(CancellationToken cancellationToken);
}

public sealed class NewsCollectionOrchestrator(
    ICompanyRepository companyRepository,
    INewsArticleRepository newsArticleRepository,
    ICollectionRunRepository collectionRunRepository,
    INewsProviderFactory providerFactory,
    IDuplicateDetector duplicateDetector,
    INotificationQueue notificationQueue,
    IExecutionLock executionLock,
    IClock clock,
    IOptions<WorkerOptions> workerOptions,
    IOptions<CollectionOptions> collectionOptions,
    IOptions<TelegramOptions> telegramOptions,
    ILogger<NewsCollectionOrchestrator> logger) : INewsCollectionOrchestrator
{
    private readonly ICompanyRepository _companyRepository = companyRepository;
    private readonly INewsArticleRepository _newsArticleRepository = newsArticleRepository;
    private readonly ICollectionRunRepository _collectionRunRepository = collectionRunRepository;
    private readonly INewsProviderFactory _providerFactory = providerFactory;
    private readonly IDuplicateDetector _duplicateDetector = duplicateDetector;
    private readonly INotificationQueue _notificationQueue = notificationQueue;
    private readonly IExecutionLock _executionLock = executionLock;
    private readonly IClock _clock = clock;
    private readonly WorkerOptions _workerOptions = workerOptions.Value;
    private readonly CollectionOptions _collectionOptions = collectionOptions.Value;
    private readonly TelegramOptions _telegramOptions = telegramOptions.Value;
    private readonly ILogger<NewsCollectionOrchestrator> _logger = logger;

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var lockHandle = await _executionLock.TryAcquireAsync(
            _workerOptions.LockName,
            TimeSpan.FromSeconds(_workerOptions.LockTimeoutSeconds),
            cancellationToken);

        if (lockHandle is null)
        {
            _logger.LogWarning("Collection cycle skipped because another worker already holds lock {LockName}.", _workerOptions.LockName);
            return;
        }

        var runId = await _collectionRunRepository.StartRunAsync("Scheduled", Environment.MachineName, cancellationToken);
        var totalCreated = 0;
        var totalDuplicates = 0;
        var totalErrors = 0;

        try
        {
            var targets = await _companyRepository.GetActiveCollectionTargetsAsync(cancellationToken);
            var lookbackFromUtc = _clock.UtcNow.AddDays(-_collectionOptions.TitleDuplicateLookbackDays);

            foreach (var target in targets)
            {
                var itemStartedAtUtc = _clock.UtcNow;
                var fetchedCount = 0;
                var createdCount = 0;
                var duplicateCount = 0;
                var errorCount = 0;
                string status = "Succeeded";
                string? errorMessage = null;
                var createdArticles = new List<CreatedArticleNotification>();

                try
                {
                    var provider = _providerFactory.GetRequired(target.ProviderType);
                    var result = await provider.FetchAsync(new ProviderQuery
                    {
                        CompanyProviderMappingId = target.CompanyProviderMappingId,
                        CompanyId = target.CompanyId,
                        CompanyName = target.CompanyName,
                        CompanyCode = target.CompanyCode,
                        ProviderId = target.ProviderId,
                        ProviderName = target.ProviderName,
                        ProviderType = target.ProviderType,
                        RssCollectionMode = target.RssCollectionMode,
                        QueryText = target.Query,
                        ProviderConfigJson = target.ProviderConfigJson,
                        Keywords = target.Keywords,
                        TargetLabel = target.TargetLabel,
                        MaxArticles = _collectionOptions.MaxArticlesPerProvider
                    }, cancellationToken);

                    fetchedCount = result.Articles.Count;

                    foreach (var incoming in result.Articles)
                    {
                        var articleResult = await ProcessArticleAsync(target, incoming, lookbackFromUtc, cancellationToken);
                        if (articleResult.Created)
                        {
                            createdCount++;
                            totalCreated++;
                            createdArticles.Add(articleResult.Notification!);
                        }

                        if (articleResult.Duplicate)
                        {
                            duplicateCount++;
                            totalDuplicates++;
                        }

                        if (articleResult.Error)
                        {
                            errorCount++;
                            totalErrors++;
                        }
                    }

                    if (createdArticles.Count > 0)
                    {
                        await EnqueueNotificationsAsync(target, createdArticles, cancellationToken);
                    }

                    if (errorCount > 0)
                    {
                        status = createdCount > 0 || duplicateCount > 0 ? "CompletedWithErrors" : "Failed";
                        errorMessage = $"Article processing errors: {errorCount}";
                    }
                }
                catch (Exception ex)
                {
                    status = "Failed";
                    errorMessage = ex.Message;
                    totalErrors++;
                    _logger.LogError(ex, "Collection failed for company {CompanyId}, provider {ProviderId}, target {TargetLabel}.", target.CompanyId, target.ProviderId, target.TargetLabel);
                }
                finally
                {
                    await _collectionRunRepository.AddRunItemAsync(
                        runId,
                        target.CompanyId,
                        target.ProviderId,
                        target.TargetLabel,
                        status,
                        fetchedCount,
                        createdCount,
                        duplicateCount,
                        errorMessage,
                        itemStartedAtUtc,
                        _clock.UtcNow,
                        cancellationToken);
                }
            }

            var runStatus = totalErrors > 0 ? (totalCreated > 0 || totalDuplicates > 0 ? "CompletedWithErrors" : "Failed") : "Succeeded";
            var runMessage = totalErrors > 0 ? $"Created={totalCreated}, Duplicates={totalDuplicates}, Errors={totalErrors}" : null;
            await _collectionRunRepository.CompleteRunAsync(runId, runStatus, totalCreated, totalDuplicates, totalErrors, runMessage, cancellationToken);
        }
        catch (Exception ex)
        {
            await _collectionRunRepository.CompleteRunAsync(runId, "Failed", totalCreated, totalDuplicates, totalErrors + 1, ex.Message, cancellationToken);
            _logger.LogError(ex, "Collection cycle failed.");
            throw;
        }
    }

    private async Task<(bool Created, bool Duplicate, bool Error, CreatedArticleNotification? Notification)> ProcessArticleAsync(
        CollectionTarget target,
        ProviderArticleDto incoming,
        DateTime lookbackFromUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            if (await _duplicateDetector.IsDuplicateAsync(target.CompanyId, incoming, lookbackFromUtc, cancellationToken))
            {
                return (false, true, false, null);
            }

            var normalizedUrl = UrlNormalizer.Normalize(incoming.Url);
            var article = new NewsArticle
            {
                CompanyId = target.CompanyId,
                ProviderId = target.ProviderId,
                ExternalArticleId = incoming.ExternalArticleId,
                Title = incoming.Title,
                NormalizedTitle = TitleNormalizer.Normalize(incoming.Title),
                Url = normalizedUrl,
                UrlHash = HashUtility.ComputeSha256(normalizedUrl),
                Summary = incoming.Summary,
                PublishedAtUtc = incoming.PublishedAtUtc,
                CollectedAtUtc = _clock.UtcNow,
                SourceName = incoming.SourceName,
                Author = incoming.Author,
                ContentSnippet = incoming.ContentSnippet,
                RawJson = _collectionOptions.StoreRawPayload ? JsonSerializer.Serialize(incoming) : null
            };

            var articleId = await _newsArticleRepository.InsertAsync(article, cancellationToken);
            return (true, false, false, new CreatedArticleNotification
            {
                ArticleId = articleId,
                CompanyName = target.CompanyName,
                ProviderName = target.ProviderName,
                Title = incoming.Title,
                Url = normalizedUrl
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Article processing failed for company {CompanyId}, provider {ProviderId}, url {Url}.", target.CompanyId, target.ProviderId, incoming.Url);
            return (false, false, true, null);
        }
    }

    private async Task EnqueueNotificationsAsync(CollectionTarget target, IReadOnlyCollection<CreatedArticleNotification> createdArticles, CancellationToken cancellationToken)
    {
        if (!_telegramOptions.SendEnabled)
        {
            return;
        }

        NotificationBatch batch;
        if (createdArticles.Count <= _telegramOptions.ImmediateArticleThreshold)
        {
            foreach (var article in createdArticles)
            {
                batch = new NotificationBatch
                {
                    ChatId = _telegramOptions.ChatId,
                    MessageText = BuildIndividualMessage(article),
                    ParseMode = "HTML",
                    ArticleIds = new[] { article.ArticleId }
                };

                await _notificationQueue.EnqueueAsync(batch, cancellationToken);
            }

            return;
        }

        batch = new NotificationBatch
        {
            ChatId = _telegramOptions.ChatId,
            MessageText = BuildDigestMessage(target, createdArticles),
            ParseMode = "HTML",
            ArticleIds = createdArticles.Select(article => article.ArticleId).ToArray()
        };

        await _notificationQueue.EnqueueAsync(batch, cancellationToken);
    }

    private string BuildIndividualMessage(CreatedArticleNotification article)
    {
        var escapedCompany = WebUtility.HtmlEncode(article.CompanyName);
        var escapedProvider = WebUtility.HtmlEncode(article.ProviderName);
        var linkedTitle = BuildLinkedTitle(article.Title, article.Url);
        return $"[{escapedCompany}] {linkedTitle}{Environment.NewLine}Provider: {escapedProvider}";
    }

    private string BuildDigestMessage(CollectionTarget target, IReadOnlyCollection<CreatedArticleNotification> createdArticles)
    {
        var provider = WebUtility.HtmlEncode(target.ProviderName);
        var company = WebUtility.HtmlEncode(target.CompanyName);
        var links = createdArticles.Take(_telegramOptions.DigestLinkCount)
            .Select(article => $"- {BuildLinkedTitle(article.Title, article.Url)}")
            .ToArray();

        var remainingCount = createdArticles.Count - links.Length;
        var remainingText = remainingCount > 0 ? $"{Environment.NewLine}외 {remainingCount}건" : string.Empty;

        return $"<b>[{company}] 신규 기사 {createdArticles.Count}건</b>{Environment.NewLine}" +
               $"Provider: {provider}{Environment.NewLine}{Environment.NewLine}" +
               string.Join(Environment.NewLine, links) +
               remainingText;
    }

    private string BuildLinkedTitle(string title, string url)
    {
        var trimmedTitle = title.Length > _telegramOptions.TitleMaxLength
            ? string.Concat(title.AsSpan(0, _telegramOptions.TitleMaxLength), "...")
            : title;

        return $"<a href=\"{WebUtility.HtmlEncode(url)}\">{WebUtility.HtmlEncode(trimmedTitle)}</a>";
    }

    private sealed class CreatedArticleNotification
    {
        public required long ArticleId { get; init; }
        public required string CompanyName { get; init; }
        public required string ProviderName { get; init; }
        public required string Title { get; init; }
        public required string Url { get; init; }
    }
}
