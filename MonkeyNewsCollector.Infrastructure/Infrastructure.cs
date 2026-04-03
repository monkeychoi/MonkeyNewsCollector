using System.Data;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using System.Xml.Linq;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MonkeyNewsCollector.Application.Abstractions;
using MonkeyNewsCollector.Application.Configuration;
using MonkeyNewsCollector.Application.Utilities;
using MonkeyNewsCollector.Contracts;
using MonkeyNewsCollector.Domain.Entities;
using MonkeyNewsCollector.Domain.Enums;

namespace MonkeyNewsCollector.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddMonkeyNewsInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient();
        services.AddSingleton<ISqlConnectionFactory, SqlConnectionFactory>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IExecutionLock, DapperExecutionLock>();
        services.AddSingleton<INewsProviderFactory, NewsProviderFactory>();
        services.AddSingleton<INewsProvider, MockNewsProvider>();
        services.AddSingleton<INewsProvider, RssNewsProvider>();
        services.AddSingleton<INotificationQueue, InMemoryNotificationQueue>();
        services.AddScoped<ICompanyRepository, CompanyRepository>();
        services.AddScoped<INewsArticleRepository, NewsArticleRepository>();
        services.AddScoped<ICollectionRunRepository, CollectionRunRepository>();
        services.AddScoped<IDuplicateDetector, SimpleDuplicateDetector>();
        services.AddScoped<ITelegramNotifier, TelegramBotNotifier>();
        services.AddScoped<INewsQueryService, NewsQueryService>();
        return services;
    }

    public static IServiceCollection AddMonkeyNewsViewerInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ISqlConnectionFactory, SqlConnectionFactory>();
        services.AddScoped<INewsQueryService, NewsQueryService>();
        return services;
    }
}

public interface ISqlConnectionFactory
{
    IDbConnection CreateConnection();
}

internal sealed class SqlConnectionFactory(IConfiguration configuration) : ISqlConnectionFactory
{
    private readonly string _connectionString = configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

    public IDbConnection CreateConnection() => new SqlConnection(_connectionString);
}

internal sealed class InMemoryNotificationQueue : INotificationQueue
{
    private readonly Channel<NotificationBatch> _channel = Channel.CreateUnbounded<NotificationBatch>();

    public ValueTask EnqueueAsync(NotificationBatch batch, CancellationToken cancellationToken)
        => _channel.Writer.WriteAsync(batch, cancellationToken);

    public ValueTask<NotificationBatch> DequeueAsync(CancellationToken cancellationToken)
        => _channel.Reader.ReadAsync(cancellationToken);
}

internal sealed class DapperExecutionLock(ISqlConnectionFactory connectionFactory) : IExecutionLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(string lockName, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();
        if (connection is not SqlConnection sqlConnection)
        {
            throw new InvalidOperationException("SQL execution lock requires SqlConnection.");
        }

        await sqlConnection.OpenAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("@Resource", lockName);
        parameters.Add("@LockMode", "Exclusive");
        parameters.Add("@LockOwner", "Session");
        parameters.Add("@LockTimeout", (int)timeout.TotalMilliseconds);
        parameters.Add("@DbPrincipal", "public");
        parameters.Add("@ReturnValue", dbType: DbType.Int32, direction: ParameterDirection.ReturnValue);

        await sqlConnection.ExecuteAsync(
            new CommandDefinition(
                "sp_getapplock",
                parameters,
                commandType: CommandType.StoredProcedure,
                cancellationToken: cancellationToken));

        var result = parameters.Get<int>("@ReturnValue");
        if (result < 0)
        {
            await sqlConnection.DisposeAsync();
            return null;
        }

        return new SqlExecutionLockHandle(sqlConnection, lockName);
    }

    private sealed class SqlExecutionLockHandle(SqlConnection connection, string lockName) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                var parameters = new DynamicParameters();
                parameters.Add("@Resource", lockName);
                parameters.Add("@LockOwner", "Session");
                parameters.Add("@DbPrincipal", "public");

                await connection.ExecuteAsync(
                    new CommandDefinition(
                        "sp_releaseapplock",
                        parameters,
                        commandType: CommandType.StoredProcedure));
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}

internal sealed class CompanyRepository(ISqlConnectionFactory connectionFactory, IOptions<DatabaseOptions> databaseOptions) : ICompanyRepository
{
    private const string TargetSql = @"
SELECT
    m.CompanyProviderMappingId,
    c.CompanyId,
    c.Name AS CompanyName,
    c.Code AS CompanyCode,
    p.ProviderId,
    p.Name AS ProviderName,
    p.ProviderType,
    p.ConfigJson AS ProviderConfigJson,
    COALESCE(NULLIF(LTRIM(RTRIM(m.Query)), ''), c.Name) AS Query
FROM dbo.Companies c
INNER JOIN dbo.CompanyProviderMappings m ON m.CompanyId = c.CompanyId AND m.IsActive = 1
INNER JOIN dbo.Providers p ON p.ProviderId = m.ProviderId AND p.IsActive = 1
WHERE c.IsActive = 1
ORDER BY c.CompanyId, p.ProviderId, m.CompanyProviderMappingId;";

    private const string KeywordSql = @"
SELECT
    CompanyId,
    Keyword
FROM dbo.CompanyKeywords
WHERE IsActive = 1
ORDER BY CompanyId, KeywordId;";

    private readonly int _commandTimeoutSeconds = databaseOptions.Value.CommandTimeoutSeconds;

    public async Task<IReadOnlyCollection<CollectionTarget>> GetActiveCollectionTargetsAsync(CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var targetRows = (await connection.QueryAsync<TargetRow>(new CommandDefinition(TargetSql, commandTimeout: _commandTimeoutSeconds, cancellationToken: cancellationToken))).ToArray();
        var keywordRows = (await connection.QueryAsync<KeywordRow>(new CommandDefinition(KeywordSql, commandTimeout: _commandTimeoutSeconds, cancellationToken: cancellationToken))).ToArray();

        var keywordsByCompanyId = keywordRows
            .GroupBy(row => row.CompanyId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyCollection<string>)group
                    .Select(row => row.Keyword)
                    .Where(keyword => !string.IsNullOrWhiteSpace(keyword))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray());

        return targetRows.Select(row =>
        {
            var keywords = keywordsByCompanyId.TryGetValue(row.CompanyId, out var values)
                ? values
                : Array.Empty<string>();

            var rssMode = ResolveRssCollectionMode(row.ProviderConfigJson);
            return new CollectionTarget
            {
                CompanyProviderMappingId = row.CompanyProviderMappingId,
                CompanyId = row.CompanyId,
                CompanyName = row.CompanyName,
                CompanyCode = row.CompanyCode,
                ProviderId = row.ProviderId,
                ProviderName = row.ProviderName,
                ProviderType = row.ProviderType,
                ProviderConfigJson = row.ProviderConfigJson,
                RssCollectionMode = rssMode,
                Query = row.Query,
                Keywords = keywords,
                TargetLabel = BuildTargetLabel(row.Query, keywords, rssMode)
            };
        }).ToArray();
    }

    private static RssCollectionMode ResolveRssCollectionMode(string? providerConfigJson)
    {
        if (string.IsNullOrWhiteSpace(providerConfigJson))
        {
            return RssCollectionMode.Search;
        }

        try
        {
            var config = JsonSerializer.Deserialize<RssProviderConfiguration>(providerConfigJson, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (config?.RssCollectionMode is null)
            {
                return RssCollectionMode.Search;
            }

            return Enum.TryParse<RssCollectionMode>(config.RssCollectionMode, true, out var mode)
                ? mode
                : RssCollectionMode.Search;
        }
        catch
        {
            return RssCollectionMode.Search;
        }
    }

    private static string BuildTargetLabel(string query, IReadOnlyCollection<string> keywords, RssCollectionMode rssMode)
    {
        var labelSource = keywords.Count > 0 ? string.Join(", ", keywords) : query;
        if (string.IsNullOrWhiteSpace(labelSource))
        {
            return "Default";
        }

        return labelSource.Length > 200 ? string.Concat(labelSource.AsSpan(0, 197), "...") : labelSource;
    }

    private sealed class TargetRow
    {
        public long CompanyProviderMappingId { get; init; }
        public long CompanyId { get; init; }
        public string CompanyName { get; init; } = string.Empty;
        public string? CompanyCode { get; init; }
        public int ProviderId { get; init; }
        public string ProviderName { get; init; } = string.Empty;
        public ProviderType ProviderType { get; init; }
        public string? ProviderConfigJson { get; init; }
        public string Query { get; init; } = string.Empty;
    }

    private sealed class KeywordRow
    {
        public long CompanyId { get; init; }
        public string Keyword { get; init; } = string.Empty;
    }

    private sealed class RssProviderConfiguration
    {
        public string? RssCollectionMode { get; init; }
    }
}

internal sealed class NewsArticleRepository(ISqlConnectionFactory connectionFactory, IOptions<DatabaseOptions> databaseOptions) : INewsArticleRepository
{
    private readonly int _commandTimeoutSeconds = databaseOptions.Value.CommandTimeoutSeconds;

    public async Task<bool> ExistsByUrlHashAsync(string urlHash, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.NewsArticles WHERE UrlHash = @UrlHash;",
            new { UrlHash = urlHash },
            commandTimeout: _commandTimeoutSeconds,
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<bool> ExistsByNormalizedTitleAsync(long companyId, string normalizedTitle, DateTime lookbackFromUtc, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(1)
FROM dbo.NewsArticles
WHERE CompanyId = @CompanyId
  AND NormalizedTitle = @NormalizedTitle
  AND CollectedAtUtc >= @LookbackFromUtc;",
            new { CompanyId = companyId, NormalizedTitle = normalizedTitle, LookbackFromUtc = lookbackFromUtc },
            commandTimeout: _commandTimeoutSeconds,
            cancellationToken: cancellationToken));
        return count > 0;
    }

    public async Task<long> InsertAsync(NewsArticle article, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO dbo.NewsArticles
(
    CompanyId,
    ProviderId,
    ExternalArticleId,
    Title,
    NormalizedTitle,
    Url,
    UrlHash,
    Summary,
    PublishedAtUtc,
    CollectedAtUtc,
    SourceName,
    Author,
    ContentSnippet,
    RawJson
)
OUTPUT INSERTED.ArticleId
VALUES
(
    @CompanyId,
    @ProviderId,
    @ExternalArticleId,
    @Title,
    @NormalizedTitle,
    @Url,
    @UrlHash,
    @Summary,
    @PublishedAtUtc,
    @CollectedAtUtc,
    @SourceName,
    @Author,
    @ContentSnippet,
    @RawJson
);", article, commandTimeout: _commandTimeoutSeconds, cancellationToken: cancellationToken));
    }
}

internal sealed class CollectionRunRepository(ISqlConnectionFactory connectionFactory, IOptions<DatabaseOptions> databaseOptions) : ICollectionRunRepository
{
    private readonly int _commandTimeoutSeconds = databaseOptions.Value.CommandTimeoutSeconds;

    public async Task<long> StartRunAsync(string triggerType, string? machineName, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO dbo.CollectionRuns (StartedAtUtc, Status, TriggerType, MachineName)
OUTPUT INSERTED.CollectionRunId
VALUES (SYSUTCDATETIME(), 'Running', @TriggerType, @MachineName);",
            new { TriggerType = triggerType, MachineName = machineName },
            commandTimeout: _commandTimeoutSeconds,
            cancellationToken: cancellationToken));
    }

    public async Task CompleteRunAsync(long collectionRunId, string status, int createdCount, int duplicateCount, int errorCount, string? message, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
UPDATE dbo.CollectionRuns
SET FinishedAtUtc = SYSUTCDATETIME(),
    Status = @Status,
    CreatedCount = @CreatedCount,
    DuplicateCount = @DuplicateCount,
    ErrorCount = @ErrorCount,
    Message = @Message
WHERE CollectionRunId = @CollectionRunId;",
            new { CollectionRunId = collectionRunId, Status = status, CreatedCount = createdCount, DuplicateCount = duplicateCount, ErrorCount = errorCount, Message = message },
            commandTimeout: _commandTimeoutSeconds,
            cancellationToken: cancellationToken));
    }

    public async Task AddRunItemAsync(long collectionRunId, long companyId, int providerId, string keyword, string status, int fetchedCount, int createdCount, int duplicateCount, string? errorMessage, DateTime startedAtUtc, DateTime finishedAtUtc, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(@"
INSERT INTO dbo.CollectionRunItems
(
    CollectionRunId,
    CompanyId,
    ProviderId,
    Keyword,
    Status,
    FetchedCount,
    CreatedCount,
    DuplicateCount,
    ErrorMessage,
    StartedAtUtc,
    FinishedAtUtc
)
VALUES
(
    @CollectionRunId,
    @CompanyId,
    @ProviderId,
    @Keyword,
    @Status,
    @FetchedCount,
    @CreatedCount,
    @DuplicateCount,
    @ErrorMessage,
    @StartedAtUtc,
    @FinishedAtUtc
);",
            new { CollectionRunId = collectionRunId, CompanyId = companyId, ProviderId = providerId, Keyword = keyword, Status = status, FetchedCount = fetchedCount, CreatedCount = createdCount, DuplicateCount = duplicateCount, ErrorMessage = errorMessage, StartedAtUtc = startedAtUtc, FinishedAtUtc = finishedAtUtc },
            commandTimeout: _commandTimeoutSeconds,
            cancellationToken: cancellationToken));
    }
}

internal sealed class TelegramBotNotifier(IHttpClientFactory httpClientFactory, IOptions<TelegramOptions> telegramOptions) : ITelegramNotifier
{
    public async Task SendAsync(TelegramMessage message, CancellationToken cancellationToken)
    {
        var options = telegramOptions.Value;
        if (string.IsNullOrWhiteSpace(options.BotToken))
        {
            throw new InvalidOperationException("Telegram bot token is missing.");
        }

        var client = httpClientFactory.CreateClient();
        using var response = await client.PostAsJsonAsync(
            $"https://api.telegram.org/bot{options.BotToken}/sendMessage",
            new
            {
                chat_id = message.ChatId,
                text = message.Text,
                parse_mode = message.ParseMode,
                disable_web_page_preview = true
            },
            cancellationToken);

        if ((int)response.StatusCode == 429)
        {
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
            var retryAfterSeconds = TryReadRetryAfterSeconds(responseText) ?? 5;
            await Task.Delay(TimeSpan.FromSeconds(retryAfterSeconds), cancellationToken);

            using var retryResponse = await client.PostAsJsonAsync(
                $"https://api.telegram.org/bot{options.BotToken}/sendMessage",
                new
                {
                    chat_id = message.ChatId,
                    text = message.Text,
                    parse_mode = message.ParseMode,
                    disable_web_page_preview = true
                },
                cancellationToken);

            retryResponse.EnsureSuccessStatusCode();
            return;
        }

        response.EnsureSuccessStatusCode();
    }

    private static int? TryReadRetryAfterSeconds(string responseText)
    {
        try
        {
            using var document = JsonDocument.Parse(responseText);
            if (document.RootElement.TryGetProperty("parameters", out var parameters) &&
                parameters.TryGetProperty("retry_after", out var retryAfter))
            {
                return retryAfter.GetInt32();
            }
        }
        catch
        {
        }

        return null;
    }
}

internal sealed class NewsProviderFactory(IEnumerable<INewsProvider> providers) : INewsProviderFactory
{
    private readonly IReadOnlyDictionary<ProviderType, INewsProvider> _providers = providers.ToDictionary(x => x.ProviderType);

    public INewsProvider GetRequired(ProviderType providerType)
    {
        if (_providers.TryGetValue(providerType, out var provider))
        {
            return provider;
        }

        throw new InvalidOperationException($"Provider '{providerType}' is not registered.");
    }
}

internal sealed class MockNewsProvider(IConfiguration configuration) : INewsProvider
{
    public ProviderType ProviderType => ProviderType.Mock;

    public Task<ProviderFetchResult> FetchAsync(ProviderQuery query, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Providers:Mock:Enabled", true))
        {
            return Task.FromResult(new ProviderFetchResult());
        }

        var count = Math.Max(configuration.GetValue<int?>("Providers:Mock:SeedArticlesPerRun") ?? 3, 1);
        var now = DateTime.UtcNow;
        var key = HashUtility.ComputeSha256($"{query.CompanyId}:{query.CompanyProviderMappingId}:{query.QueryText}");
        var keywordLabel = query.Keywords.FirstOrDefault() ?? query.CompanyName;
        var articles = Enumerable.Range(1, count)
            .Select(index =>
            {
                var articleKey = key[..12];
                return new ProviderArticleDto
                {
                    ExternalArticleId = $"mock-{articleKey}-{index}",
                    Title = $"{query.CompanyName} mock headline {index} for {keywordLabel}",
                    Url = $"https://mock.local/articles/{articleKey}/{index}",
                    Summary = $"Generated mock summary for {query.CompanyName} at {now:O}.",
                    PublishedAtUtc = now.AddMinutes(-index),
                    SourceName = "Mock Provider",
                    Author = "System",
                    ContentSnippet = "This article was generated by the mock provider.",
                    RawPayload = JsonSerializer.Serialize(new { query.CompanyName, query.Keywords, Index = index, GeneratedAtUtc = now })
                };
            })
            .ToArray();

        return Task.FromResult(new ProviderFetchResult { Articles = articles });
    }
}

internal sealed class RssNewsProvider(IConfiguration configuration, IHttpClientFactory httpClientFactory) : INewsProvider
{
    public ProviderType ProviderType => ProviderType.Rss;

    public async Task<ProviderFetchResult> FetchAsync(ProviderQuery query, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Providers:Rss:Enabled"))
        {
            return new ProviderFetchResult();
        }

        var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(configuration.GetValue<int?>("Providers:Rss:TimeoutSeconds") ?? 30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(configuration.GetValue<string>("Providers:Rss:UserAgent") ?? "MonkeyNewsCollector/1.0");

        var xml = await client.GetStringAsync(query.QueryText, cancellationToken);
        var document = XDocument.Parse(xml);
        var items = document.Descendants()
            .Where(element => element.Name.LocalName is "item" or "entry")
            .Take(query.MaxArticles)
            .Select(item => new ProviderArticleDto
            {
                Title = GetElementValue(item, "title") ?? string.Empty,
                Url = GetLink(item) ?? string.Empty,
                Summary = GetElementValue(item, "description") ?? GetElementValue(item, "summary"),
                PublishedAtUtc = ParseDate(GetElementValue(item, "pubDate") ?? GetElementValue(item, "published") ?? GetElementValue(item, "updated")),
                SourceName = query.ProviderName,
                Author = GetElementValue(item, "author"),
                ContentSnippet = GetElementValue(item, "description") ?? GetElementValue(item, "summary"),
                RawPayload = item.ToString(SaveOptions.DisableFormatting)
            })
            .Where(article => !string.IsNullOrWhiteSpace(article.Title) && !string.IsNullOrWhiteSpace(article.Url));

        var articles = query.RssCollectionMode == RssCollectionMode.FeedFilter
            ? items.Where(article => MatchesAnyKeyword(article, query.Keywords)).ToArray()
            : items.ToArray();

        return new ProviderFetchResult { Articles = articles };
    }

    private static bool MatchesAnyKeyword(ProviderArticleDto article, IReadOnlyCollection<string> keywords)
    {
        if (keywords.Count == 0)
        {
            return true;
        }

        var haystack = string.Join(
            ' ',
            new[]
            {
                article.Title,
                article.Summary,
                article.ContentSnippet,
                article.Author,
                article.SourceName
            }.Where(value => !string.IsNullOrWhiteSpace(value)));

        foreach (var keyword in keywords)
        {
            if (string.IsNullOrWhiteSpace(keyword))
            {
                continue;
            }

            if (haystack.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetElementValue(XElement item, string localName)
        => item.Elements().FirstOrDefault(element => element.Name.LocalName == localName)?.Value;

    private static string? GetLink(XElement item)
        => item.Elements().FirstOrDefault(element => element.Name.LocalName == "link")?.Attribute("href")?.Value
           ?? item.Elements().FirstOrDefault(element => element.Name.LocalName == "link")?.Value;

    private static DateTime? ParseDate(string? rawDate)
        => DateTime.TryParse(rawDate, out var parsed) ? parsed.ToUniversalTime() : null;
}

internal sealed class NewsQueryService(ISqlConnectionFactory connectionFactory) : INewsQueryService
{
    public async Task<IReadOnlyCollection<CompanyLookupItem>> GetCompaniesAsync(CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var rows = await connection.QueryAsync<CompanyLookupItem>(new CommandDefinition(@"
SELECT
    CompanyId,
    Name,
    Code
FROM dbo.Companies
WHERE IsActive = 1
ORDER BY Name;", cancellationToken: cancellationToken));

        return rows.ToArray();
    }

    public async Task<IReadOnlyCollection<NewsArticleListItem>> SearchArticlesAsync(NewsSearchCriteria criteria, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        var limit = criteria.Limit <= 0 ? 200 : Math.Min(criteria.Limit, 1000);
        var rows = await connection.QueryAsync<NewsArticleListItem>(new CommandDefinition(@"
SELECT TOP (@Limit)
    a.ArticleId,
    a.CompanyId,
    c.Name AS CompanyName,
    a.Title,
    a.Url,
    p.Name AS ProviderName,
    a.SourceName,
    a.PublishedAtUtc,
    a.CollectedAtUtc
FROM dbo.NewsArticles a
INNER JOIN dbo.Companies c ON c.CompanyId = a.CompanyId
INNER JOIN dbo.Providers p ON p.ProviderId = a.ProviderId
WHERE (@CompanyId IS NULL OR a.CompanyId = @CompanyId)
  AND (@FromUtc IS NULL OR a.CollectedAtUtc >= @FromUtc)
  AND (@ToUtcExclusive IS NULL OR a.CollectedAtUtc < @ToUtcExclusive)
  AND (@TitleKeyword IS NULL OR a.Title LIKE '%' + @TitleKeyword + '%')
ORDER BY COALESCE(a.PublishedAtUtc, a.CollectedAtUtc) DESC, a.ArticleId DESC;",
            new
            {
                Limit = limit,
                criteria.CompanyId,
                criteria.FromUtc,
                criteria.ToUtcExclusive,
                TitleKeyword = string.IsNullOrWhiteSpace(criteria.TitleKeyword) ? null : criteria.TitleKeyword.Trim()
            },
            cancellationToken: cancellationToken));

        return rows.ToArray();
    }
}
internal sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}

internal sealed class SimpleDuplicateDetector(INewsArticleRepository newsArticleRepository) : IDuplicateDetector
{
    public async Task<bool> IsDuplicateAsync(long companyId, ProviderArticleDto article, DateTime lookbackFromUtc, CancellationToken cancellationToken)
    {
        var normalizedUrl = UrlNormalizer.Normalize(article.Url);
        var urlHash = HashUtility.ComputeSha256(normalizedUrl);
        if (await newsArticleRepository.ExistsByUrlHashAsync(urlHash, cancellationToken))
        {
            return true;
        }

        var normalizedTitle = TitleNormalizer.Normalize(article.Title);
        if (string.IsNullOrWhiteSpace(normalizedTitle))
        {
            return false;
        }

        return await newsArticleRepository.ExistsByNormalizedTitleAsync(companyId, normalizedTitle, lookbackFromUtc, cancellationToken);
    }
}



