using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortafolioApi.DTOs.LeadHunter;

namespace PortafolioApi.Services;

public class JobScraperService : IJobScraperService
{
    public const string HttpClientName = "JobScraper";

    private const string GetOnBoardSearchBaseUrl = "https://www.getonbrd.com/api/v0/search/jobs";
    private const string RemotiveUrl = "https://remotive.com/api/remote-jobs?category=software-dev&limit=50";
    private const string ArbeitnowUrl = "https://www.arbeitnow.com/api/job-board-api";
    private const int MaxDescriptionLength = 1500;
    private const int MaxJobAgeDays = 30;

    private static readonly string[] GetOnBoardQueries =
    [
        "react",
        "net",
        "fullstack",
        "backend",
        "laravel"
    ];

    private static readonly Regex StackKeywordsRegex = new(
        @"(?i)(\breact\b|(?<!\w)\.net\b|\bdotnet\b|(?<!\w)c#(?!\w)|\bcsharp\b|\bfull[\s-]?stack\b|\bback[\s-]?end\b|\bapis?\b|\bsoftware\s+(developer|engineer)\b|\bdesarrollador\b|\bphp\b|\blaravel\b|\bpostgresql\b|\btypescript\b)",
        RegexOptions.Compiled);

    private static readonly Regex EnglishNotRequiredRegex = new(
        @"(?i)(ingl[eé]s\s+no\s+(requerido|necesario|excluyente|obligatorio)|no\s+requiere\s+ingl[eé]s|sin\s+requisito\s+de\s+ingl[eé]s|english\s+not\s+required)",
        RegexOptions.Compiled);

    private static readonly Regex EnglishRequiredRegex = new(
        @"(?i)(fluent\s+english|english\s+fluency|advanced\s+english|english\s+required|proficient\s+in\s+english|strong\s+english|excellent\s+english|business\s+english|native\s+english|spoken\s+english|conversational\s+english|ingl[eé]s\s+(avanzado|fluido|conversacional|obligatorio|excluyente|indispensable|requerido)|requiere\s+ingl[eé]s|dominio\s+(del\s+)?ingl[eé]s|\bbiling[uü]e\b|\bbilingual\b|\bc1\b|\bc2\b|\bb2\+?\b)",
        RegexOptions.Compiled);

    private static readonly Regex SpanishIndicatorsRegex = new(
        @"(?i)\b(experiencia|desarrollo|desarrollador|requisitos|conocimientos|empresa|equipo|remoto|a[ñn]os|tecnolog[ií]as|trabajo|servicios|soluciones|proyectos|sistemas?|funciones|buscamos|habilidades|ingenier[ií]a|postular|beneficios|contrato|integraci[oó]n|plataformas?)\b",
        RegexOptions.Compiled);

    private static readonly Regex LatamColombiaRegex = new(
        @"(?i)\b(colombia|medell[ií]n|bogot[aá]|cali|barranquilla|latam|latinoam[eé]rica|am[eé]rica\s+latina|hispanoam[eé]rica|espa[ñn]a|espa[ñn]ol|remoto)\b",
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
        "getonbrd.com",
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
        var getOnBoardTasks = GetOnBoardQueries
            .Select(q => FetchFromGetOnBoardAsync(q, cancellationToken))
            .ToList();

        var remotiveTask = FetchFromRemotiveAsync(cancellationToken);
        var arbeitnowTask = FetchFromArbeitnowAsync(cancellationToken);

        await Task.WhenAll(getOnBoardTasks.Cast<Task>().Append(remotiveTask).Append(arbeitnowTask));

        var combined = new List<RankedScrapedJob>();
        foreach (var task in getOnBoardTasks)
        {
            combined.AddRange(await task);
        }

        combined.AddRange(await remotiveTask);
        combined.AddRange(await arbeitnowTask);

        return combined
            .GroupBy(x => x.Job.ExternalId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.Priority).First())
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.Job.PublishedAt ?? DateTime.MinValue)
            .Select(x => x.Job)
            .ToList();
    }

    private async Task<List<RankedScrapedJob>> FetchFromGetOnBoardAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var results = new List<RankedScrapedJob>();

        try
        {
            var url = $"{GetOnBoardSearchBaseUrl}?query={Uri.EscapeDataString(query)}&per_page=15&expand[]=company";
            var client = _httpClientFactory.CreateClient(HttpClientName);

            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Get on Board API (query={Query}) devolvió {StatusCode}.",
                    query,
                    (int)response.StatusCode);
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

            foreach (var item in dataElement.EnumerateArray())
            {
                var id = GetScalarAsString(item, "id");
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                if (!item.TryGetProperty("attributes", out var attrs) ||
                    attrs.ValueKind != JsonValueKind.Object)
                    continue;

                var title = GetString(attrs, "title");
                var jobUrl = GetNestedString(item, "links", "public_url");
                if (string.IsNullOrWhiteSpace(jobUrl))
                    jobUrl = $"https://www.getonbrd.com/jobs/{id}";

                if (string.IsNullOrWhiteSpace(title))
                    continue;

                var publishedAt = TryParseUnixTimestamp(attrs, "published_at");
                if (publishedAt.HasValue && publishedAt.Value < cutoff)
                    continue;

                var isRemote = GetBool(attrs, "remote");
                var remoteZone = GetString(attrs, "remote_zone");
                var countries = GetStringArray(attrs, "countries");

                // Descartar ofertas estrictamente presenciales fuera de Colombia
                var isColombia = countries.Any(c => c.Contains("colombia", StringComparison.OrdinalIgnoreCase));
                if (!isRemote && countries.Count > 0 && !isColombia)
                    continue;

                var companyName = ExtractGetOnBoardCompanyName(attrs);
                var companyRawDesc = ExtractGetOnBoardCompanyDescription(attrs);

                var rawHtmlParts = new[]
                {
                    GetString(attrs, "description"),
                    GetString(attrs, "functions"),
                    GetString(attrs, "projects"),
                    GetString(attrs, "desirable"),
                    GetString(attrs, "benefits")
                };

                var combinedRawHtml = string.Join(" ", rawHtmlParts.Where(p => !string.IsNullOrWhiteSpace(p)));
                var cleanFull = StripHtml(combinedRawHtml);

                if (string.IsNullOrWhiteSpace(cleanFull))
                    continue;

                if (!MatchesStack(title, countries, cleanFull))
                    continue;

                var locationInfo = BuildLocationTag(isRemote, remoteZone, countries);
                var fullTextForFilters = $"{title} {locationInfo} {cleanFull}";

                if (RequiresExcludingEnglish(fullTextForFilters))
                    continue;

                if (!IsSpanishFriendly(title, cleanFull, isGetOnBoard: true))
                    continue;

                var priority = ComputePriority(title, locationInfo, cleanFull, isColombia, isRemote, isGetOnBoard: true);
                var descriptionWithLocation = string.IsNullOrWhiteSpace(locationInfo)
                    ? cleanFull
                    : $"Ubicación/Modalidad: {locationInfo}. {cleanFull}";

                results.Add(new RankedScrapedJob(
                    new ScrapedJobDto
                    {
                        ExternalId = Truncate($"getonbrd:{id}", 200),
                        Title = Truncate(title, 250),
                        Company = Truncate(string.IsNullOrWhiteSpace(companyName) ? "Empresa en Get on Board" : companyName, 200),
                        Source = "GetOnBoard",
                        JobUrl = Truncate(jobUrl, 1000),
                        ContactEmail = ExtractEmail($"{combinedRawHtml} {companyRawDesc}", cleanFull),
                        CleanDescription = Truncate(descriptionWithLocation, MaxDescriptionLength),
                        PublishedAt = publishedAt
                    },
                    priority));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Get on Board (query={Query}).", query);
        }

        return results;
    }

    private async Task<List<RankedScrapedJob>> FetchFromRemotiveAsync(CancellationToken cancellationToken)
    {
        var results = new List<RankedScrapedJob>();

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
                var location = GetString(job, "candidate_required_location");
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

                var fullText = $"{title} {location} {cleanFull}";
                if (RequiresExcludingEnglish(fullText))
                    continue;

                if (!IsSpanishFriendly(title, cleanFull, isGetOnBoard: false))
                    continue;

                var isColombia = fullText.Contains("colombia", StringComparison.OrdinalIgnoreCase);
                var priority = ComputePriority(title, location, cleanFull, isColombia, isRemote: true, isGetOnBoard: false);

                results.Add(new RankedScrapedJob(
                    new ScrapedJobDto
                    {
                        ExternalId = Truncate($"remotive:{id}", 200),
                        Title = Truncate(title, 250),
                        Company = Truncate(string.IsNullOrWhiteSpace(company) ? "Empresa confidencial" : company, 200),
                        Source = "Remotive",
                        JobUrl = Truncate(url, 1000),
                        ContactEmail = ExtractEmail(rawDescription, cleanFull),
                        CleanDescription = Truncate(cleanFull, MaxDescriptionLength),
                        PublishedAt = publishedAt
                    },
                    priority));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Remotive.");
        }

        return results;
    }

    private async Task<List<RankedScrapedJob>> FetchFromArbeitnowAsync(CancellationToken cancellationToken)
    {
        var results = new List<RankedScrapedJob>();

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
                var location = GetString(job, "location");
                var isRemote = GetBool(job, "remote");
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

                var fullText = $"{title} {location} {cleanFull}";
                if (RequiresExcludingEnglish(fullText))
                    continue;

                if (!IsSpanishFriendly(title, cleanFull, isGetOnBoard: false))
                    continue;

                var isColombia = fullText.Contains("colombia", StringComparison.OrdinalIgnoreCase);
                var priority = ComputePriority(title, location, cleanFull, isColombia, isRemote, isGetOnBoard: false);

                results.Add(new RankedScrapedJob(
                    new ScrapedJobDto
                    {
                        ExternalId = Truncate($"arbeitnow:{slug}", 200),
                        Title = Truncate(title, 250),
                        Company = Truncate(string.IsNullOrWhiteSpace(company) ? "Empresa confidencial" : company, 200),
                        Source = "Arbeitnow",
                        JobUrl = Truncate(url, 1000),
                        ContactEmail = ExtractEmail(rawDescription, cleanFull),
                        CleanDescription = Truncate(cleanFull, MaxDescriptionLength),
                        PublishedAt = publishedAt
                    },
                    priority));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Arbeitnow.");
        }

        return results;
    }

    private static bool RequiresExcludingEnglish(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        // Si aclara explícitamente que el inglés no es requerido, permitir la vacante
        if (EnglishNotRequiredRegex.IsMatch(text))
            return false;

        return EnglishRequiredRegex.IsMatch(text);
    }

    private static bool IsSpanishFriendly(string title, string cleanDescription, bool isGetOnBoard)
    {
        var sample = cleanDescription.Length > 1200 ? cleanDescription[..1200] : cleanDescription;
        var spanishMatches = SpanishIndicatorsRegex.Matches($"{title} {sample}").Count;

        // En Get on Board exigimos al menos 2 indicadores de español para descartar anuncios 100% en inglés
        if (isGetOnBoard)
            return spanishMatches >= 2;

        // En APIs internacionales (Remotive/Arbeitnow) exigimos redacción clara en español (≥ 3 indicadores)
        return spanishMatches >= 3;
    }

    private static int ComputePriority(
        string title,
        string location,
        string cleanDescription,
        bool isColombia,
        bool isRemote,
        bool isGetOnBoard)
    {
        var score = 0;

        if (isGetOnBoard)
            score += 3;

        if (isColombia)
            score += 4;
        else if (isRemote)
            score += 2;

        var combined = $"{title} {location} {(cleanDescription.Length > 800 ? cleanDescription[..800] : cleanDescription)}";

        if (LatamColombiaRegex.IsMatch(combined))
            score += 2;

        var spanishHits = SpanishIndicatorsRegex.Matches(combined).Count;
        if (spanishHits >= 5)
            score += 2;
        else if (spanishHits >= 2)
            score += 1;

        return score;
    }

    private static string BuildLocationTag(bool isRemote, string remoteZone, List<string> countries)
    {
        var parts = new List<string>();
        if (isRemote)
            parts.Add(string.IsNullOrWhiteSpace(remoteZone) ? "Remoto" : $"Remoto ({remoteZone})");

        if (countries.Count > 0)
            parts.Add(string.Join(", ", countries));

        return string.Join(" | ", parts);
    }

    private static string ExtractGetOnBoardCompanyName(JsonElement attrs)
    {
        if (attrs.TryGetProperty("company", out var companyObj) &&
            companyObj.ValueKind == JsonValueKind.Object &&
            companyObj.TryGetProperty("data", out var dataObj) &&
            dataObj.ValueKind == JsonValueKind.Object)
        {
            if (dataObj.TryGetProperty("attributes", out var compAttrs) &&
                compAttrs.ValueKind == JsonValueKind.Object)
            {
                var name = GetString(compAttrs, "name");
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }

            var idFallback = GetString(dataObj, "id");
            if (!string.IsNullOrWhiteSpace(idFallback))
                return idFallback;
        }

        return string.Empty;
    }

    private static string ExtractGetOnBoardCompanyDescription(JsonElement attrs)
    {
        if (attrs.TryGetProperty("company", out var companyObj) &&
            companyObj.ValueKind == JsonValueKind.Object &&
            companyObj.TryGetProperty("data", out var dataObj) &&
            dataObj.ValueKind == JsonValueKind.Object &&
            dataObj.TryGetProperty("attributes", out var compAttrs) &&
            compAttrs.ValueKind == JsonValueKind.Object)
        {
            return $"{GetString(compAttrs, "description")} {GetString(compAttrs, "long_description")}";
        }

        return string.Empty;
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

    private static string GetNestedString(JsonElement element, string parentProperty, string childProperty)
    {
        if (element.TryGetProperty(parentProperty, out var parent) &&
            parent.ValueKind == JsonValueKind.Object)
        {
            return GetString(parent, childProperty);
        }

        return string.Empty;
    }

    private static bool GetBool(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
        }

        return false;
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

    private sealed record RankedScrapedJob(ScrapedJobDto Job, int Priority);
}
