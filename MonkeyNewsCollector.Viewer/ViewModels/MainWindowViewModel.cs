using System.Collections.ObjectModel;
using System.Diagnostics;
using MonkeyNewsCollector.Application.Abstractions;
using MonkeyNewsCollector.Viewer.Infrastructure;
using MonkeyNewsCollector.Viewer.Models;

namespace MonkeyNewsCollector.Viewer.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    private readonly INewsQueryService _newsQueryService;
    private CompanyOption? _selectedCompany;
    private DateTime? _fromDate = DateTime.Today.AddDays(-3);
    private DateTime? _toDate = DateTime.Today;
    private string? _titleKeyword;
    private string _statusMessage = "준비됨";

    public MainWindowViewModel(INewsQueryService newsQueryService)
    {
        _newsQueryService = newsQueryService;
        SearchCommand = new AsyncRelayCommand(SearchAsync);
        OpenArticleCommand = new RelayCommand<string>(OpenArticle);
    }

    public ObservableCollection<CompanyOption> Companies { get; } = new();
    public ObservableCollection<ArticleRow> Articles { get; } = new();

    public CompanyOption? SelectedCompany
    {
        get => _selectedCompany;
        set => SetProperty(ref _selectedCompany, value);
    }

    public DateTime? FromDate
    {
        get => _fromDate;
        set => SetProperty(ref _fromDate, value);
    }

    public DateTime? ToDate
    {
        get => _toDate;
        set => SetProperty(ref _toDate, value);
    }

    public string? TitleKeyword
    {
        get => _titleKeyword;
        set => SetProperty(ref _titleKeyword, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public AsyncRelayCommand SearchCommand { get; }
    public RelayCommand<string> OpenArticleCommand { get; }

    public async Task InitializeAsync()
    {
        StatusMessage = "회사 목록을 불러오는 중...";
        var companies = await _newsQueryService.GetCompaniesAsync(CancellationToken.None);

        Companies.Clear();
        Companies.Add(new CompanyOption { CompanyId = null, DisplayName = "전체" });
        foreach (var company in companies)
        {
            Companies.Add(new CompanyOption
            {
                CompanyId = company.CompanyId,
                DisplayName = company.DisplayName
            });
        }

        SelectedCompany = Companies.FirstOrDefault();
        await SearchAsync();
    }

    public async Task SearchAsync()
    {
        StatusMessage = "조회 중...";

        var criteria = new NewsSearchCriteria
        {
            CompanyId = SelectedCompany?.CompanyId,
            FromUtc = ToUtcStartOfDay(FromDate),
            ToUtcExclusive = ToUtcStartOfNextDay(ToDate),
            TitleKeyword = string.IsNullOrWhiteSpace(TitleKeyword) ? null : TitleKeyword.Trim(),
            Limit = 200
        };

        var items = await _newsQueryService.SearchArticlesAsync(criteria, CancellationToken.None);
        Articles.Clear();

        foreach (var item in items)
        {
            Articles.Add(new ArticleRow
            {
                ArticleId = item.ArticleId,
                CompanyName = item.CompanyName,
                Title = item.Title,
                Url = item.Url,
                ProviderName = item.ProviderName,
                SourceName = item.SourceName,
                PublishedAtLocal = item.PublishedAtUtc?.ToLocalTime(),
                CollectedAtLocal = item.CollectedAtUtc.ToLocalTime()
            });
        }

        StatusMessage = $"총 {Articles.Count}건 조회됨";
    }

    private static DateTime? ToUtcStartOfDay(DateTime? localDate)
        => localDate is null
            ? null
            : DateTime.SpecifyKind(localDate.Value.Date, DateTimeKind.Local).ToUniversalTime();

    private static DateTime? ToUtcStartOfNextDay(DateTime? localDate)
        => localDate is null
            ? null
            : DateTime.SpecifyKind(localDate.Value.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();

    private static void OpenArticle(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(url)
        {
            UseShellExecute = true
        });
    }
}
