using System.Globalization;
using CodexBarWindows.Services;

namespace CodexBarWindows.Providers;

internal sealed class OpenAIUsageProvider : IUsageProvider
{
    private readonly ConfigLocator _configLocator;
    private readonly HttpClient _httpClient;

    public OpenAIUsageProvider(ConfigLocator configLocator, HttpClient httpClient)
    {
        _configLocator = configLocator;
        _httpClient = httpClient;
    }

    public string Id => "openai";

    public string DisplayName => "OpenAI";

    public async Task<ProviderSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var resolvedConfig = _configLocator.Resolve();
        var openAiProvider = resolvedConfig.Config?.GetProvider("openai");
        var (adminKey, fromEnvironment) = OpenAIAdminClient.ResolveAdminKey(openAiProvider);
        var projectId = OpenAIAdminClient.ResolveProjectId(openAiProvider);

        if (string.IsNullOrWhiteSpace(adminKey))
        {
            var details = resolvedConfig.LoadError is null
                ? "No OPENAI_ADMIN_KEY or openai.apiKey found in compatible config."
                : $"No OPENAI_ADMIN_KEY found. Config was not usable: {resolvedConfig.LoadError}";

            return new ProviderSnapshot(
                Id,
                DisplayName,
                ProviderStatus.Unavailable,
                "Admin API key not configured",
                SecretSafeText.ForDisplay(details),
                Array.Empty<UsageWindow>(),
                DateTimeOffset.Now);
        }

        var now = DateTimeOffset.UtcNow;
        var startedAt = now.AddDays(-30);
        OpenAICostSummary? costSummary = null;
        OpenAIUsageSummary? usageSummary = null;
        var errors = new List<string>();

        try
        {
            costSummary = await OpenAIAdminClient.FetchCostsAsync(_httpClient, adminKey, projectId, startedAt, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add($"costs: {SecretSafeText.ForDisplay(ex.Message)}");
        }

        try
        {
            usageSummary = await OpenAIAdminClient.FetchUsageAsync(_httpClient, adminKey, projectId, startedAt, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add($"usage: {SecretSafeText.ForDisplay(ex.Message)}");
        }

        if (costSummary is null && usageSummary is null)
        {
            return new ProviderSnapshot(
                Id,
                DisplayName,
                ProviderStatus.Error,
                "Admin API requests failed",
                string.Join("; ", errors),
                Array.Empty<UsageWindow>(),
                DateTimeOffset.Now);
        }

        var windows = new List<UsageWindow>();
        if (costSummary is not null)
        {
            windows.Add(new UsageWindow("Cost today", FormatMoney(costSummary.TodayCost, costSummary.Currency)));
            windows.Add(new UsageWindow("Cost 30d", FormatMoney(costSummary.TotalCost, costSummary.Currency)));
        }

        if (usageSummary is not null)
        {
            windows.Add(new UsageWindow("Requests 30d", usageSummary.Requests.ToString("N0", CultureInfo.CurrentCulture)));
            windows.Add(new UsageWindow("Tokens 30d", usageSummary.TotalTokens.ToString("N0", CultureInfo.CurrentCulture)));
        }

        var summaryParts = new List<string>();
        if (costSummary is not null)
        {
            summaryParts.Add($"{FormatMoney(costSummary.TotalCost, costSummary.Currency)} / 30d");
        }

        if (usageSummary is not null)
        {
            summaryParts.Add($"{usageSummary.Requests:N0} requests");
        }

        var sourceLabel = fromEnvironment ? "env key" : "config key";
        if (!string.IsNullOrWhiteSpace(projectId))
        {
            sourceLabel += ", project scoped";
        }

        var status = errors.Count == 0 ? ProviderStatus.Available : ProviderStatus.Warning;
        var detailsText = errors.Count == 0
            ? $"Fetched OpenAI Admin API usage and costs using {sourceLabel}."
            : $"Partial OpenAI Admin API result using {sourceLabel}. {string.Join("; ", errors)}";

        return new ProviderSnapshot(
            Id,
            DisplayName,
            status,
            string.Join("; ", summaryParts),
            detailsText,
            windows,
            DateTimeOffset.Now);
    }

    private static string FormatMoney(decimal value, string currency)
    {
        return string.Equals(currency, "usd", StringComparison.OrdinalIgnoreCase)
            ? value.ToString("$0.00", CultureInfo.InvariantCulture)
            : $"{currency.ToUpperInvariant()} {value:0.00}";
    }
}
