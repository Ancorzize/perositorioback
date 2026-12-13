using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PortafolioApi.Data;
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
    private const int MaxJobsToReturn = 10;

    private static readonly string[] GetOnBoardQueries =
    [
        "desarrollador",
        "full stack",
        "backend",
        "frontend",
        "react",
        "net",
        "software"
    ];

    private static readonly Regex StackKeywordsRegex = new(
        @"(?i)(\breact\b|(?<!\w)\.net\b|\bdotnet\b|(?<!\w)c#(?!\w)|\bcsharp\b|\bjavascript\b|\btypescript\b|\bnode(\.?js)?\b|\bsql\b|\bpostgresql\b|\bapis?\b|\bfull[\s-]?stack\b|\bback[\s-]?end\b|\bfront[\s-]?end\b|\bdesarrollo\s+web\b|\bdesarrollador\b|\bsoftware\s+(developer|engineer)\b|\bphp\b|\blaravel\b)",
        RegexOptions.Compiled);

    private static readonly Regex EnglishNotRequiredRegex = new(
        @"(?i)(ingl[eé]s\s+no\s+(requerido|necesario|excluyente|obligatorio)|no\s+requiere\s+ingl[eé]s|sin\s+requisito\s+de\s+ingl[eé]s|english\s+not\s+required)",
        RegexOptions.Compiled);

    private static readonly Regex EnglishRequiredRegex = new(
        @"(?i)(fluent\s+english|english\s+fluency|advanced\s+english|english\s+required|proficient\s+in\s+english|strong\s+english|excellent\s+english|business\s+english|native\s+english|spoken\s+english|conversational\s+english|ingl[eé]s\s+(avanzado|fluido|conversacional|obligatorio|excluyente|indispensable|requerido)|requiere\s+ingl[eé]s|dominio\s+(del\s+)?ingl[eé]s|\bbiling[uü]e\b|\bbilingual\b|\bc1\b|\bc2\b)",
        RegexOptions.Compiled);

    private static readonly Regex SpanishIndicatorsRegex = new(
        @"(?i)\b(experiencia|desarrollo|desarrollador|requisitos|conocimientos|empresa|equipo|remoto|a[ñn]os|tecnolog[ií]as|trabajo|servicios|soluciones|proyectos|sistemas?|funciones|buscamos|habilidades|ingenier[ií]a|postular|beneficios|contrato|integraci[oó]n|plataformas?|web|aplicaciones)\b",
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

    private readonly PortafolioDbContext _context;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<JobScraperService> _logger;

    public JobScraperService(
        PortafolioDbContext context,
        IHttpClientFactory httpClientFactory,
        ILogger<JobScraperService> logger)
    {
        _context = context;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<List<ScrapedJobDto>> FetchRelevantJobsAsync(CancellationToken cancellationToken = default)
    {
        var result = await FetchRelevantJobsWithStatsAsync(cancellationToken);
        return result.Jobs;
    }

    public async Task<JobScrapeResultDto> FetchRelevantJobsWithStatsAsync(CancellationToken cancellationToken = default)
    {
        var stats = new JobScrapeStatsDto();

        var getOnBoardTasks = GetOnBoardQueries
            .Select(q => FetchRawFromGetOnBoardAsync(q, cancellationToken))
            .ToList();

        var remotiveTask = FetchRawFromRemotiveAsync(cancellationToken);
        var arbeitnowTask = FetchRawFromArbeitnowAsync(cancellationToken);

        await Task.WhenAll(getOnBoardTasks.Cast<Task>().Append(remotiveTask).Append(arbeitnowTask));

        var rawCandidates = new List<RawJobCandidate>();
        foreach (var task in getOnBoardTasks)
        {
            var items = await task;
            stats.GetOnBoardFetched += items.Count;
            rawCandidates.AddRange(items);
        }

        var remotiveItems = await remotiveTask;
        var arbeitnowItems = await arbeitnowTask;
        stats.OtherSourcesFetched = remotiveItems.Count + arbeitnowItems.Count;
        rawCandidates.AddRange(remotiveItems);
        rawCandidates.AddRange(arbeitnowItems);

        // 1. Deduplicación por ExternalId o JobUrl antes de filtrar
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueCandidates = new List<RawJobCandidate>();

        foreach (var item in rawCandidates)
        {
            var normalizedUrl = NormalizeUrlKey(item.JobUrl);
            if (!seenIds.Add(item.ExternalId) ||
                (!string.IsNullOrEmpty(normalizedUrl) && !seenUrls.Add(normalizedUrl)))
            {
                stats.DiscardedByDuplicate++;
                continue;
            }

            uniqueCandidates.Add(item);
        }

        if (uniqueCandidates.Count == 0)
        {
            return new JobScrapeResultDto { Jobs = [], Stats = stats };
        }

        // 2. Descartar ofertas ya guardadas en la BD (por ExternalId o JobUrl)
        var candidateExternalIds = uniqueCandidates.Select(c => c.ExternalId).ToList();
        var candidateUrls = uniqueCandidates
            .Select(c => c.JobUrl.Trim())
            .Where(u => !string.IsNullOrEmpty(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var existingLeads = await _context.JobLeads
            .AsNoTracking()
            .Where(l => candidateExternalIds.Contains(l.ExternalId) || candidateUrls.Contains(l.JobUrl))
            .Select(l => new { l.ExternalId, l.JobUrl })
            .ToListAsync(cancellationToken);

        var existingIdSet = new HashSet<string>(
            existingLeads.Select(l => l.ExternalId),
            StringComparer.OrdinalIgnoreCase);

        var existingUrlSet = new HashSet<string>(
            existingLeads.Select(l => NormalizeUrlKey(l.JobUrl)).Where(u => !string.IsNullOrEmpty(u)),
            StringComparer.OrdinalIgnoreCase);

        // 3. Pre-filtro en C# (0 tokens)
        var cutoff = DateTime.UtcNow.AddDays(-MaxJobAgeDays);
        var qualified = new List<RankedScrapedJob>();

        foreach (var item in uniqueCandidates)
        {
            var normalizedUrl = NormalizeUrlKey(item.JobUrl);
            if (existingIdSet.Contains(item.ExternalId) ||
                (!string.IsNullOrEmpty(normalizedUrl) && existingUrlSet.Contains(normalizedUrl)))
            {
                stats.DiscardedByDuplicate++;
                continue;
            }

            if (item.PublishedAt.HasValue && item.PublishedAt.Value < cutoff)
            {
                stats.DiscardedByLocationOrStack++;
                continue;
            }

            // Descartar ofertas estrictamente presenciales fuera de Colombia
            if (!item.IsRemote && item.Countries.Count > 0 && !item.IsColombia)
            {
                stats.DiscardedByLocationOrStack++;
                continue;
            }

            var cleanFull = StripHtml(item.RawDescriptionHtml);
            if (string.IsNullOrWhiteSpace(cleanFull))
            {
                stats.DiscardedByLocationOrStack++;
                continue;
            }

            var fullText = $"{item.Title} {item.LocationTag} {cleanFull}";

            // Descartar requisitos excluyentes de inglés (salvo "inglés no requerido")
            if (RequiresExcludingEnglish(fullText))
            {
                stats.DiscardedByLanguageOrEnglish++;
                continue;
            }

            // Conservar solo ofertas en español o remotas orientadas a LATAM/Colombia
            var isSpanish = IsSpanishFriendly(item.Title, cleanFull, item.IsGetOnBoard);
            var isLatamRemote = item.IsRemote && (item.IsColombia || LatamColombiaRegex.IsMatch($"{item.Title} {item.LocationTag}"));

            if (!isSpanish && !isLatamRemote)
            {
                stats.DiscardedByLanguageOrEnglish++;
                continue;
            }

            // Debe mencionar al menos una tecnología relevante del stack
            if (!MatchesStack(item.Title, item.Tags, cleanFull))
            {
                stats.DiscardedByLocationOrStack++;
                continue;
            }

            var descriptionWithLocation = string.IsNullOrWhiteSpace(item.LocationTag)
                ? cleanFull
                : $"Ubicación/Modalidad: {item.LocationTag}. {cleanFull}";

            var priority = ComputePriority(
                item.Title,
                item.LocationTag,
                cleanFull,
                item.IsColombia,
                item.IsRemote,
                item.IsGetOnBoard);

            qualified.Add(new RankedScrapedJob(
                new ScrapedJobDto
                {
                    ExternalId = Truncate(item.ExternalId, 200),
                    Title = Truncate(item.Title, 250),
                    Company = Truncate(item.Company, 200),
                    Source = item.Source,
                    JobUrl = Truncate(item.JobUrl, 1000),
                    ContactEmail = ExtractEmail($"{item.RawDescriptionHtml} {item.ExtraHtmlForEmail}", cleanFull),
                    CleanDescription = Truncate(descriptionWithLocation, MaxDescriptionLength),
                    PublishedAt = item.PublishedAt
                },
                priority));
        }

        // 4. Ordenar por fecha de publicación más reciente y tomar hasta las 10 mejores nuevas
        var selected = qualified
            .OrderByDescending(x => x.Job.PublishedAt ?? DateTime.MinValue)
            .ThenByDescending(x => x.Priority)
            .Take(MaxJobsToReturn)
            .Select(x => x.Job)
            .ToList();

        stats.SelectedForAnalysis = selected.Count;

        return new JobScrapeResultDto
        {
            Jobs = selected,
            Stats = stats
        };
    }

    private async Task<List<RawJobCandidate>> FetchRawFromGetOnBoardAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var results = new List<RawJobCandidate>();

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

            foreach (var item in dataElement.EnumerateArray())
            {
                var id = GetScalarAsString(item, "id");
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                if (!item.TryGetProperty("attributes", out var attrs) ||
                    attrs.ValueKind != JsonValueKind.Object)
                    continue;

                var title = GetString(attrs, "title");
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                var jobUrl = GetNestedString(item, "links", "public_url");
                if (string.IsNullOrWhiteSpace(jobUrl))
                    jobUrl = $"https://www.getonbrd.com/jobs/{id}";

                var isRemote = GetBool(attrs, "remote");
                var remoteZone = GetString(attrs, "remote_zone");
                var countries = GetStringArray(attrs, "countries");
                var isColombia = countries.Any(c => c.Contains("colombia", StringComparison.OrdinalIgnoreCase));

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
                var locationTag = BuildLocationTag(isRemote, remoteZone, countries);

                results.Add(new RawJobCandidate
                {
                    ExternalId = $"getonbrd:{id}",
                    Title = title,
                    Company = string.IsNullOrWhiteSpace(companyName) ? "Empresa en Get on Board" : companyName,
                    Source = "GetOnBoard",
                    JobUrl = jobUrl,
                    RawDescriptionHtml = combinedRawHtml,
                    ExtraHtmlForEmail = companyRawDesc,
                    LocationTag = locationTag,
                    Countries = countries,
                    Tags = [query],
                    IsRemote = isRemote,
                    IsColombia = isColombia,
                    IsGetOnBoard = true,
                    PublishedAt = TryParseUnixTimestamp(attrs, "published_at")
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Get on Board (query={Query}).", query);
        }

        return results;
    }

    private async Task<List<RawJobCandidate>> FetchRawFromRemotiveAsync(CancellationToken cancellationToken)
    {
        var results = new List<RawJobCandidate>();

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

            foreach (var job in jobsElement.EnumerateArray())
            {
                var id = GetScalarAsString(job, "id");
                var title = GetString(job, "title");
                var company = GetString(job, "company_name");
                var url = GetString(job, "url");
                var location = GetString(job, "candidate_required_location");
                var rawDescription = GetString(job, "description");
                var tags = GetStringArray(job, "tags");

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
                    continue;

                results.Add(new RawJobCandidate
                {
                    ExternalId = $"remotive:{id}",
                    Title = title,
                    Company = string.IsNullOrWhiteSpace(company) ? "Empresa confidencial" : company,
                    Source = "Remotive",
                    JobUrl = url,
                    RawDescriptionHtml = rawDescription,
                    LocationTag = location,
                    Countries = [],
                    Tags = tags,
                    IsRemote = true,
                    IsColombia = location.Contains("colombia", StringComparison.OrdinalIgnoreCase),
                    IsGetOnBoard = false,
                    PublishedAt = TryParseIsoDate(GetString(job, "publication_date"))
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error al consultar ofertas en Remotive.");
        }

        return results;
    }

    private async Task<List<RawJobCandidate>> FetchRawFromArbeitnowAsync(CancellationToken cancellationToken)
    {
        var results = new List<RawJobCandidate>();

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

                if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
                    continue;

                results.Add(new RawJobCandidate
                {
                    ExternalId = $"arbeitnow:{slug}",
                    Title = title,
                    Company = string.IsNullOrWhiteSpace(company) ? "Empresa confidencial" : company,
                    Source = "Arbeitnow",
                    JobUrl = url,
                    RawDescriptionHtml = rawDescription,
                    LocationTag = location,
                    Countries = string.IsNullOrWhiteSpace(location) ? [] : [location],
                    Tags = tags,
                    IsRemote = isRemote,
                    IsColombia = location.Contains("colombia", StringComparison.OrdinalIgnoreCase),
                    IsGetOnBoard = false,
                    PublishedAt = TryParseUnixTimestamp(job, "created_at")
                });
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

        if (EnglishNotRequiredRegex.IsMatch(text))
            return false;

        return EnglishRequiredRegex.IsMatch(text);
    }

    private static bool IsSpanishFriendly(string title, string cleanDescription, bool isGetOnBoard)
    {
        var sample = cleanDescription.Length > 1200 ? cleanDescription[..1200] : cleanDescription;
        var spanishMatches = SpanishIndicatorsRegex.Matches($"{title} {sample}").Count;

        if (isGetOnBoard)
            return spanishMatches >= 2;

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

        var descPreview = cleanDescription.Length > 1000 ? cleanDescription[..1000] : cleanDescription;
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

    private static string NormalizeUrlKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;

        return url.Trim().TrimEnd('/').ToLowerInvariant();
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

    private sealed class RawJobCandidate
    {
        public string ExternalId { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Company { get; init; } = string.Empty;
        public string Source { get; init; } = string.Empty;
        public string JobUrl { get; init; } = string.Empty;
        public string RawDescriptionHtml { get; init; } = string.Empty;
        public string ExtraHtmlForEmail { get; init; } = string.Empty;
        public string LocationTag { get; init; } = string.Empty;
        public List<string> Countries { get; init; } = [];
        public List<string> Tags { get; init; } = [];
        public bool IsRemote { get; init; }
        public bool IsColombia { get; init; }
        public bool IsGetOnBoard { get; init; }
        public DateTime? PublishedAt { get; init; }
    }

    private sealed record RankedScrapedJob(ScrapedJobDto Job, int Priority);
}
