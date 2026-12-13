using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortafolioApi.DTOs.LeadHunter;

namespace PortafolioApi.Services;

public class JobScraperService : IJobScraperService
{
    public const string HttpClientName = "JobScraper";

    private const string RemotiveUrl = "https://remotive.com/api/remote-jobs?category=software-dev&limit=50";
    private const string ArbeitnowUrl = "https://www.arbeitnow.com/api/job-board-api";
    private const int MaxDescriptionLength = 1500;
    private const int MaxJobAgeDays = 30;

    private static readonly Regex StackKeywordsRegex = new(
        @"(?i)(\breact\b|(?<!\w)\.net\b|\bdotnet\b|(?<!\w)c#(?!\w)|\bcsharp\b|\bfull[\s-]?stack\b|\bback[\s-]?end\b|\bapis?\b|\bsoftware\s+(developer|engineer)\b|\bphp\b|\blaravel\b|\bpostgresql\b|\btypescript\b)",
        RegexOptions.Compiled);

    private static readonly Regex ScriptOrStyleRegex = new(
        @"<(script|style)\b[^>]*>[\s\S]*?</\1>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new(
        @"<[^>]+>",
        RegexOptions.Compiled);

    private static readonly Regex MultiWhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled);

    private static readonly Regex EmailRegex = new(
        @"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}",
        RegexOptions.Compiled);

    private static readonly string[] IgnoredEmailFragments =
    [
        "example.com",
        "domain.com",
        "sentry.io",
        "noreply",
        "no-reply",
        "donotreply",
        ".png",
        ".jpg",
        ".jpeg",
        ".gif",
        ".svg",
        ".webp"
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<JobScraperService> _logger;

    public JobScraperService(
        IHttpClientFactory httpClientFactory,
        ILogger<JobScraperService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<List<ScrapedJobDto>> FetchRelevantJobsAsync(CancellationToken cancellationToken = default)
    {
        var remotiveTask = FetchFromRemotiveAsync(cancellationToken);
        var arbeitnowTask = FetchFromArbeitnowAsync(cancellationToken);

        await Task.WhenAll(remotiveTask, arbeitnowTask);

        var combined = new List<ScrapedJobDto>();
        combined.AddRange(await remotiveTask);
        combined.AddRange(await arbeitnowTask);

        return combined
            .GroupBy(j => j.ExternalId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(j => j.PublishedAt ?? DateTime.MinValue)
            .ToList();
    }

    private async Task<List<ScrapedJobDto>> FetchFromRemotiveAsync(CancellationToken cancellationToken)
    {
        var results = new List<ScrapedJobDto>();

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(RemotiveUrl, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Remotive API devolvió {StatusCode}.", (int)response.StatusCode);
                return results;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("jobs", out var jobsElement) ||
                jobsElement.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            var cutoff = DateTime.UtcNow.AddDays(-MaxJobAgeDays);

            foreach (var job in jobsElement.EnumerateArray())
            {
                var id = GetScalarAsString(job, "id");
                var title = GetString(job, "title");
                var company = GetString(job, "company_name");
                var url = GetString(job, "url");
                var rawDescription = GetString(job, "description");
                var tags = GetStringArray(job, "tags");
                var publishedAt = TryParseIsoDate(GetString(job, "publication_date"));

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (publishedAt.HasValue && publishedAt.Value < cutoff)
                    continue;

                var cleanFull = StripHtml(rawDescription);
                if (!MatchesStack(title, tags, cleanFull))
                    continue;

                results.Add(new ScrapedJobDto
                {
                    ExternalId = Truncate($"remotive:{id}", 200),
                    Title = Truncate(title, 250),
                    Company = Truncate(string.IsNullOrWhiteSpace(company) ? "Empresa confidencial" : company, 200),
                    Source = "Remotive",
                    JobUrl = Truncate(url, 1000),
                    ContactEmail = ExtractEmail(rawDescription, cleanFull),
                    CleanDescription = Truncate(cleanFull, MaxDescriptionLength),
                    PublishedAt = publishedAt
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Remotive.");
        }

        return results;
    }

    private async Task<List<ScrapedJobDto>> FetchFromArbeitnowAsync(CancellationToken cancellationToken)
    {
        var results = new List<ScrapedJobDto>();

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(ArbeitnowUrl, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Arbeitnow API devolvió {StatusCode}.", (int)response.StatusCode);
                return results;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("data", out var dataElement) ||
                dataElement.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            var cutoff = DateTime.UtcNow.AddDays(-MaxJobAgeDays);

            foreach (var job in dataElement.EnumerateArray())
            {
                var slug = GetString(job, "slug");
                var title = GetString(job, "title");
                var company = GetString(job, "company_name");
                var url = GetString(job, "url");
                var rawDescription = GetString(job, "description");
                var tags = GetStringArray(job, "tags");
                var publishedAt = TryParseUnixTimestamp(job, "created_at");

                if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (publishedAt.HasValue && publishedAt.Value < cutoff)
                    continue;

                var cleanFull = StripHtml(rawDescription);
                if (!MatchesStack(title, tags, cleanFull))
                    continue;

                results.Add(new ScrapedJobDto
                {
                    ExternalId = Truncate($"arbeitnow:{slug}", 200),
                    Title = Truncate(title, 250),
                    Company = Truncate(string.IsNullOrWhiteSpace(company) ? "Empresa confidencial" : company, 200),
                    Source = "Arbeitnow",
                    JobUrl = Truncate(url, 1000),
                    ContactEmail = ExtractEmail(rawDescription, cleanFull),
                    CleanDescription = Truncate(cleanFull, MaxDescriptionLength),
                    PublishedAt = publishedAt
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Arbeitnow.");
        }

        return results;
    }

    private static bool MatchesStack(string title, List<string> tags, string cleanDescription)
    {
        if (StackKeywordsRegex.IsMatch(title))
            return true;

        if (tags.Count > 0 && StackKeywordsRegex.IsMatch(string.Join(' ', tags)))
            return true;

        var descPreview = cleanDescription.Length > 800 ? cleanDescription[..800] : cleanDescription;
        return StackKeywordsRegex.IsMatch(descPreview);
    }

    private static string StripHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;

        var withoutScripts = ScriptOrStyleRegex.Replace(html, " ");
        var withoutTags = HtmlTagRegex.Replace(withoutScripts, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return MultiWhitespaceRegex.Replace(decoded, " ").Trim();
    }

    private static string? ExtractEmail(string? rawHtml, string cleanText)
    {
        var combined = $"{cleanText} {rawHtml}";
        foreach (Match match in EmailRegex.Matches(combined))
        {
            var candidate = match.Value.Trim().TrimEnd('.', ',', ';', ')').ToLowerInvariant();
            if (candidate.Length > 200)
                continue;

            var isIgnored = IgnoredEmailFragments.Any(f =>
                candidate.Contains(f, StringComparison.OrdinalIgnoreCase));

            if (!isIgnored)
                return candidate;
        }

        return null;
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString()?.Trim() ?? string.Empty;

        return string.Empty;
    }

    private static string GetScalarAsString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop))
            return string.Empty;

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString()?.Trim() ?? string.Empty,
            JsonValueKind.Number => prop.GetRawText(),
            _ => string.Empty
        };
    }

    private static List<string> GetStringArray(JsonElement element, string propertyName)
    {
        var list = new List<string>();
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var value = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value))
                    list.Add(value);
            }
        }

        return list;
    }

    private static DateTime? TryParseIsoDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return DateTime.TryParse(value, out var parsed)
            ? parsed.ToUniversalTime()
            : null;
    }

    private static DateTime? TryParseUnixTimestamp(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop))
            return null;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var seconds))
        {
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
            }
            catch
            {
                return null;
            }
        }

        if (prop.ValueKind == JsonValueKind.String)
            return TryParseIsoDate(prop.GetString() ?? string.Empty);

        return null;
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
