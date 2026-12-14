using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using Microsoft.EntityFrameworkCore;
using PortafolioApi.Data;
using PortafolioApi.DTOs.LeadHunter;

namespace PortafolioApi.Services;

public class JobScraperService : IJobScraperService
{
    public const string HttpClientName = "JobScraper";
    public const string BrowserHttpClientName = "ComputrabajoBrowser";

    private const string GetOnBoardSearchBaseUrl = "https://www.getonbrd.com/api/v0/search/jobs";
    private const string ComputrabajoBaseUrl = "https://co.computrabajo.com";
    private const string RemotiveUrl = "https://remotive.com/api/remote-jobs?category=software-dev&limit=20";
    private const string ArbeitnowUrl = "https://www.arbeitnow.com/api/job-board-api";

    private const int MaxDescriptionLength = 1500;
    private const int MaxJobAgeDays = 14;
    private const int MaxJobsToReturn = 10;
    private const int MaxComputrabajoDetailFetches = 5;
    private const int ComputrabajoDetailDelayMs = 800;

    private static readonly string[] GetOnBoardQueries =
    [
        "desarrollador",
        "react",
        "backend",
        "full stack",
        "net",
        "frontend",
        "software"
    ];

    private static readonly string[] ComputrabajoSearchUrls =
    [
        "https://co.computrabajo.com/trabajo-de-desarrollador",
        "https://co.computrabajo.com/trabajo-de-programador",
        "https://co.computrabajo.com/trabajo-de-desarrollador-full-stack",
        "https://co.computrabajo.com/trabajo-de-desarrollador-net",
        "https://co.computrabajo.com/trabajo-de-desarrollador-react",
        "https://co.computrabajo.com/trabajo-de-desarrollador-en-medellin"
    ];

    private static readonly string[] ColombiaRssFeedUrls =
    [
        "https://www.bing.com/search?q=site%3Amagneto365.com+OR+site%3Aelempleo.com+desarrollador+software+colombia&format=rss",
        "https://www.bing.com/search?q=site%3Aco.linkedin.com%2Fjobs+desarrollador+react+OR+net+colombia&format=rss"
    ];

    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");

    private static readonly Regex DevRoleTitleRegex = new(
        @"(?i)(\bdesarrollador(?:a)?\b|\bdeveloper\b|\bsoftware\b|\bprogramador(?:a)?\b|\bingenier[oa]\b|\bfull[\s-]?stack\b|\bback[\s-]?end\b|\bfront[\s-]?end\b|\bweb\b)",
        RegexOptions.Compiled);

    private static readonly Regex StackKeywordsRegex = new(
        @"(?i)(\breact\b|(?<!\w)\.net\b|\bdotnet\b|(?<!\w)c#(?!\w)|\bcsharp\b|\bfull[\s-]?stack\b|\bback[\s-]?end\b|\bfront[\s-]?end\b|\bdesarrollador(?:a)?\s+web\b|\bdesarrollo\s+web\b|\bsoftware\b|\bjavascript\b|\btypescript\b|\bnode(?:\.?js)?\b|\bsql\b|\bpostgresql\b|\bapis?\b|\bphp\b|\blaravel\b|\bjava\b|\bpython\b)",
        RegexOptions.Compiled);

    private static readonly Regex EnglishNotRequiredRegex = new(
        @"(?i)(ingl[eé]s\s+no\s+(requerido|necesario|excluyente|obligatorio)|no\s+requiere\s+ingl[eé]s|sin\s+requisito\s+de\s+ingl[eé]s|english\s+not\s+required)",
        RegexOptions.Compiled);

    // Solo descarta si exige explícitamente inglés avanzado (fluent english, english required, C1, C2)
    private static readonly Regex EnglishRequiredRegex = new(
        @"(?i)(fluent\s+english|english\s+required|\bc1\b|\bc2\b)",
        RegexOptions.Compiled);

    private static readonly Regex RemotiveAllowedLocationRegex = new(
        @"(?i)(worldwide|anywhere|latam|latin\s+america|americas|south\s+america|colombia)",
        RegexOptions.Compiled);

    private static readonly Regex SpanishIndicatorsRegex = new(
        @"(?i)\b(experiencia|desarrollo|desarrollador|requisitos|conocimientos|empresa|equipo|remoto|a[ñn]os|tecnolog[ií]as|trabajo|servicios|soluciones|proyectos|sistemas?|funciones|buscamos|habilidades|ingenier[ií]a|postular|beneficios|contrato|integraci[oó]n|plataformas?|web|aplicaciones|vacante|colombia|medell[ií]n|bogot[aá])\b",
        RegexOptions.Compiled);

    private static readonly Regex LatamColombiaRegex = new(
        @"(?i)\b(colombia|medell[ií]n|bogot[aá]|cali|barranquilla|antioquia|cundinamarca|latam|latinoam[eé]rica|am[eé]rica\s+latina|hispanoam[eé]rica|espa[ñn]a|espa[ñn]ol|remoto)\b",
        RegexOptions.Compiled);

    private static readonly Regex RelativeTimeRegex = new(
        @"(?i)hace\s+(\d+)\s+(minuto|minutos|hora|horas|d[ií]a|d[ií]as|semana|semanas)",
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
        "computrabajo.com",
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
        var result = await ScrapeAllJobsAsync(cancellationToken);
        return result.Jobs;
    }

    public Task<JobScrapeResultDto> FetchRelevantJobsWithStatsAsync(CancellationToken cancellationToken = default)
    {
        return ScrapeAllJobsAsync(cancellationToken);
    }

    public async Task<JobScrapeResultDto> ScrapeAllJobsAsync(CancellationToken cancellationToken = default)
    {
        var stats = new JobScrapeStatsDto();

        var existingLeads = await _context.JobLeads
            .AsNoTracking()
            .Select(l => new { l.ExternalId, l.JobUrl })
            .ToListAsync(cancellationToken);

        var existingIdSet = new HashSet<string>(
            existingLeads.Select(l => l.ExternalId),
            StringComparer.OrdinalIgnoreCase);

        var existingUrlSet = new HashSet<string>(
            existingLeads.Select(l => NormalizeUrlKey(l.JobUrl)).Where(u => !string.IsNullOrEmpty(u)),
            StringComparer.OrdinalIgnoreCase);

        // Ejecutar fuentes principales en paralelo con aislamiento de errores
        var getOnBoardTask = ScrapeGetOnBoardAllAsync(cancellationToken);
        var computrabajoTask = ScrapeComputrabajoColombiaAsync(existingIdSet, existingUrlSet, stats, cancellationToken);
        var colombiaRssTask = ScrapeColombiaRssFeedsAsync(cancellationToken);
        var arbeitnowTask = FetchRawFromArbeitnowAsync(cancellationToken);

        await Task.WhenAll(getOnBoardTask, computrabajoTask, colombiaRssTask, arbeitnowTask);

        var getOnBoardItems = await getOnBoardTask;
        var computrabajoItems = await computrabajoTask;
        var colombiaRssItems = await colombiaRssTask;
        var arbeitnowItems = await arbeitnowTask;

        // Respaldo Remotive si Computrabajo devolvió 403 o 0 resultados (o si hubo pocas ofertas)
        var remotiveItems = new List<RawJobCandidate>();
        if (stats.ComputrabajoStatusCode == (int)HttpStatusCode.Forbidden || computrabajoItems.Count == 0)
        {
            stats.RemotiveFallbackUsed = true;
            Console.WriteLine($"[LEADHUNTER] Activando respaldo Remotive (Computrabajo count={computrabajoItems.Count}, HTTP={stats.ComputrabajoStatusCode?.ToString() ?? "N/A"}).");
            remotiveItems = await FetchRawFromRemotiveAsync(cancellationToken);
        }

        stats.GetOnBoardFetched = getOnBoardItems.Count;
        stats.ComputrabajoFetched = computrabajoItems.Count;
        stats.ColombiaRssFetched = colombiaRssItems.Count;
        stats.OtherSourcesFetched = remotiveItems.Count + arbeitnowItems.Count;

        var rawCandidates = new List<RawJobCandidate>();
        rawCandidates.AddRange(computrabajoItems);
        rawCandidates.AddRange(getOnBoardItems);
        rawCandidates.AddRange(colombiaRssItems);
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
            LogScrapeSummary(stats);
            return new JobScrapeResultDto { Jobs = [], Stats = stats };
        }

        // 2. Pre-filtro tolerante en C# (0 tokens)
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

            // Filtro de ubicación flexible por fuente
            if (item.IsGetOnBoard)
            {
                var isAllowedGetOnBoardLocation =
                    item.IsRemote ||
                    item.IsColombia ||
                    item.IsLatam ||
                    item.Countries.Count == 0;

                if (!isAllowedGetOnBoardLocation)
                {
                    stats.DiscardedByLocationOrStack++;
                    continue;
                }
            }
            else if (item.IsRemotiveFallback)
            {
                var isAllowedRemotiveLocation =
                    string.IsNullOrWhiteSpace(item.LocationTag) ||
                    RemotiveAllowedLocationRegex.IsMatch(item.LocationTag);

                if (!isAllowedRemotiveLocation)
                {
                    stats.DiscardedByLocationOrStack++;
                    continue;
                }
            }
            else if (!item.IsRemote && item.Countries.Count > 0 && !item.IsColombia)
            {
                stats.DiscardedByLocationOrStack++;
                continue;
            }

            var cleanFull = StripHtml(item.RawDescriptionHtml);
            if (string.IsNullOrWhiteSpace(cleanFull))
            {
                cleanFull = item.Title;
            }

            var fullText = $"{item.Title} {item.LocationTag} {cleanFull}";

            // Solo descartar por idioma si exige explícitamente inglés avanzado (fluent english, english required, C1, C2)
            if (RequiresExcludingEnglish(fullText))
            {
                stats.DiscardedByLanguageOrEnglish++;
                continue;
            }

            // En fuentes internacionales fuera de Remotive fallback (ej. Arbeitnow), requerir español o LATAM/Colombia
            if (!item.IsSpanishSource && !item.IsRemotiveFallback)
            {
                var isSpanish = IsSpanishFriendly(item.Title, cleanFull);
                var isLatam = item.IsColombia || item.IsLatam || LatamColombiaRegex.IsMatch($"{item.Title} {item.LocationTag}");
                if (!isSpanish && !isLatam)
                {
                    stats.DiscardedByLanguageOrEnglish++;
                    continue;
                }
            }

            // Filtro de rol/stack tolerante (OR): palabras de desarrollo en título O stack en título/tags/descripción
            if (!MatchesRoleOrStack(item.Title, item.Tags, cleanFull))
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
                item.IsSpanishSource,
                item.HasFullDetail);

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

        // 3. Priorizar español/Colombia/LATAM y fecha reciente, limitando a 10 vacantes para Gemini
        var selected = qualified
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.Job.PublishedAt ?? DateTime.MinValue)
            .Take(MaxJobsToReturn)
            .Select(x => x.Job)
            .ToList();

        stats.SelectedForAnalysis = selected.Count;
        LogScrapeSummary(stats);

        return new JobScrapeResultDto
        {
            Jobs = selected,
            Stats = stats
        };
    }

    private static void LogScrapeSummary(JobScrapeStatsDto stats)
    {
        Console.WriteLine(
            $"[LEADHUNTER-SUMMARY] GOB={stats.GetOnBoardFetched} | CT={stats.ComputrabajoFetched}(HTTP:{stats.ComputrabajoStatusCode?.ToString() ?? "N/A"},det:{stats.ComputrabajoDetailsFetched}) | RSS={stats.ColombiaRssFetched} | Other={stats.OtherSourcesFetched}(remFallback:{stats.RemotiveFallbackUsed}) | Dup={stats.DiscardedByDuplicate} | Lang={stats.DiscardedByLanguageOrEnglish} | LocStack={stats.DiscardedByLocationOrStack} | Selected={stats.SelectedForAnalysis}");
    }

    private async Task<List<RawJobCandidate>> ScrapeComputrabajoColombiaAsync(
        IReadOnlySet<string> existingIds,
        IReadOnlySet<string> existingUrls,
        JobScrapeStatsDto stats,
        CancellationToken cancellationToken)
    {
        var collected = new List<RawJobCandidate>();

        try
        {
            var client = _httpClientFactory.CreateClient(BrowserHttpClientName);

            foreach (var searchUrl in ComputrabajoSearchUrls)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    using var response = await client.GetAsync(searchUrl, cancellationToken);
                    var statusCode = (int)response.StatusCode;
                    stats.ComputrabajoStatusCode = statusCode;

                    if (!response.IsSuccessStatusCode)
                    {
                        Console.WriteLine($"[LEADHUNTER-CT] url='{searchUrl}' | StatusCode={statusCode} | Parsed=0");
                        _logger.LogWarning(
                            "Computrabajo Colombia ({Url}) devolvió HTTP {StatusCode}.",
                            searchUrl,
                            statusCode);

                        // Si el servidor bloquea con 403/429, no insistir con más peticiones
                        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                            break;

                        continue;
                    }

                    var html = await response.Content.ReadAsStringAsync(cancellationToken);
                    var parsedOffers = ParseComputrabajoListingHtml(html);

                    Console.WriteLine($"[LEADHUNTER-CT] url='{searchUrl}' | StatusCode={statusCode} | Parsed={parsedOffers.Count}");
                    collected.AddRange(parsedOffers);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"[LEADHUNTER-CT] url='{searchUrl}' | ERROR={ex.Message}");
                    _logger.LogWarning(ex, "Error al consultar listado de Computrabajo ({Url}).", searchUrl);
                }
            }

            var uniqueComputrabajo = collected
                .GroupBy(c => c.ExternalId, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(c => c.PublishedAt ?? DateTime.MinValue)
                .ToList();

            var candidatesForDetail = uniqueComputrabajo
                .Where(c =>
                    !existingIds.Contains(c.ExternalId) &&
                    !existingUrls.Contains(NormalizeUrlKey(c.JobUrl)))
                .Take(MaxComputrabajoDetailFetches)
                .ToList();

            for (var i = 0; i < candidatesForDetail.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (i > 0)
                {
                    await Task.Delay(ComputrabajoDetailDelayMs, cancellationToken);
                }

                var offer = candidatesForDetail[i];
                try
                {
                    using var detailResponse = await client.GetAsync(offer.JobUrl, cancellationToken);
                    if (!detailResponse.IsSuccessStatusCode)
                    {
                        _logger.LogWarning(
                            "Computrabajo detalle ({Url}) devolvió HTTP {StatusCode}.",
                            offer.JobUrl,
                            (int)detailResponse.StatusCode);
                        continue;
                    }

                    var detailHtml = await detailResponse.Content.ReadAsStringAsync(cancellationToken);
                    var detailContent = ParseComputrabajoDetailHtml(detailHtml);

                    if (!string.IsNullOrWhiteSpace(detailContent))
                    {
                        offer.RawDescriptionHtml = detailContent;
                        offer.HasFullDetail = true;
                        stats.ComputrabajoDetailsFetched++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Error leyendo detalle de Computrabajo ({Url}).", offer.JobUrl);
                }
            }

            return uniqueComputrabajo;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error general al consultar Computrabajo Colombia.");
            return collected;
        }
    }

    private static List<RawJobCandidate> ParseComputrabajoListingHtml(string html)
    {
        var results = new List<RawJobCandidate>();
        if (string.IsNullOrWhiteSpace(html))
            return results;

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var articles = doc.DocumentNode.SelectNodes("//article[contains(@class, 'box_offer')]");
        if (articles is not null && articles.Count > 0)
        {
            foreach (var article in articles)
            {
                var dataId = article.GetAttributeValue("data-id", string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(dataId))
                    dataId = article.GetAttributeValue("id", string.Empty).Trim();

                var titleLink = article.SelectSingleNode(".//a[contains(@class, 'js-o-link')]")
                                ?? article.SelectSingleNode(".//h2//a[@href]");

                if (titleLink is null)
                    continue;

                var title = MultiWhitespaceRegex.Replace(WebUtility.HtmlDecode(titleLink.InnerText), " ").Trim();
                var href = CleanComputrabajoHref(titleLink.GetAttributeValue("href", string.Empty));

                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(href))
                    continue;

                var absoluteUrl = BuildAbsoluteComputrabajoUrl(href);
                if (string.IsNullOrWhiteSpace(dataId))
                    dataId = ComputeShortHash(absoluteUrl);

                var companyNode = article.SelectSingleNode(".//a[@offer-grid-article-company-url]")
                                  ?? article.SelectSingleNode(".//p[contains(@class, 'dFlex')]//a")
                                  ?? article.SelectSingleNode(".//p[contains(@class, 'dFlex')]");

                var company = companyNode is null
                    ? "Empresa confidencial (Colombia)"
                    : MultiWhitespaceRegex.Replace(WebUtility.HtmlDecode(companyNode.InnerText), " ").Trim();

                if (string.IsNullOrWhiteSpace(company))
                    company = "Empresa confidencial (Colombia)";

                var locationNode = article.SelectSingleNode(".//p[contains(@class, 'fs16') and not(contains(@class, 'dFlex'))]//span")
                                   ?? article.SelectSingleNode(".//p[contains(@class, 'fs16') and not(contains(@class, 'dFlex'))]");

                var location = locationNode is null
                    ? "Colombia"
                    : MultiWhitespaceRegex.Replace(WebUtility.HtmlDecode(locationNode.InnerText), " ").Trim();

                if (string.IsNullOrWhiteSpace(location))
                    location = "Colombia";

                var dateNode = article.SelectSingleNode(".//p[contains(@class, 'fc_aux')]");
                var dateText = dateNode is null
                    ? string.Empty
                    : MultiWhitespaceRegex.Replace(WebUtility.HtmlDecode(dateNode.InnerText), " ").Trim();

                var publishedAt = ParseSpanishRelativeDate(dateText) ?? DateTime.UtcNow.AddDays(-2);
                var snippetText = $"{title} en {company} ({location}). {dateText}".Trim();
                var isRemote = snippetText.Contains("remoto", StringComparison.OrdinalIgnoreCase) ||
                               snippetText.Contains("teletrabajo", StringComparison.OrdinalIgnoreCase);

                results.Add(new RawJobCandidate
                {
                    ExternalId = $"computrabajo:{dataId}",
                    Title = title,
                    Company = company,
                    Source = "Computrabajo CO",
                    JobUrl = absoluteUrl,
                    RawDescriptionHtml = snippetText,
                    LocationTag = $"{location}, Colombia",
                    Countries = ["Colombia"],
                    Tags = ["Colombia"],
                    IsRemote = isRemote,
                    IsColombia = true,
                    IsSpanishSource = true,
                    PublishedAt = publishedAt
                });
            }

            return results;
        }

        // Respaldo: enlaces directos js-o-link si el contenedor article cambió
        var directLinks = doc.DocumentNode.SelectNodes("//a[contains(@class, 'js-o-link')]");
        if (directLinks is null)
            return results;

        foreach (var link in directLinks)
        {
            var title = MultiWhitespaceRegex.Replace(WebUtility.HtmlDecode(link.InnerText), " ").Trim();
            var href = CleanComputrabajoHref(link.GetAttributeValue("href", string.Empty));
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(href))
                continue;

            var absoluteUrl = BuildAbsoluteComputrabajoUrl(href);
            results.Add(new RawJobCandidate
            {
                ExternalId = $"computrabajo:{ComputeShortHash(absoluteUrl)}",
                Title = title,
                Company = "Empresa en Computrabajo CO",
                Source = "Computrabajo CO",
                JobUrl = absoluteUrl,
                RawDescriptionHtml = $"{title} en Colombia",
                LocationTag = "Colombia",
                Countries = ["Colombia"],
                Tags = ["Colombia"],
                IsRemote = title.Contains("remoto", StringComparison.OrdinalIgnoreCase),
                IsColombia = true,
                IsSpanishSource = true,
                PublishedAt = DateTime.UtcNow.AddDays(-2)
            });
        }

        return results;
    }

    private static string CleanComputrabajoHref(string href)
    {
        var trimmed = href.Trim();
        var hashIdx = trimmed.IndexOf('#');
        return hashIdx >= 0 ? trimmed[..hashIdx] : trimmed;
    }

    private static string BuildAbsoluteComputrabajoUrl(string href)
    {
        return href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? href
            : $"{ComputrabajoBaseUrl}{(href.StartsWith('/') ? href : "/" + href)}";
    }

    private static string ParseComputrabajoDetailHtml(string detailHtml)
    {
        if (string.IsNullOrWhiteSpace(detailHtml))
            return string.Empty;

        var doc = new HtmlDocument();
        doc.LoadHtml(detailHtml);

        var offerNode = doc.DocumentNode.SelectSingleNode("//div[@div-link='oferta']")
                        ?? doc.DocumentNode.SelectSingleNode("//div[@description-offer]")
                        ?? doc.DocumentNode.SelectSingleNode("//div[contains(@class, 'box_detail')]");

        return offerNode?.InnerHtml ?? string.Empty;
    }

    private async Task<List<RawJobCandidate>> ScrapeColombiaRssFeedsAsync(CancellationToken cancellationToken)
    {
        var results = new List<RawJobCandidate>();
        var client = _httpClientFactory.CreateClient(BrowserHttpClientName);

        foreach (var feedUrl in ColombiaRssFeedUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, feedUrl);
                request.Headers.Accept.Clear();
                request.Headers.TryAddWithoutValidation("Accept", "application/rss+xml, application/xml, text/xml;q=0.9, */*;q=0.8");

                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[LEADHUNTER-RSS] url='{feedUrl}' | StatusCode={(int)response.StatusCode}");
                    _logger.LogWarning("RSS Colombia ({Url}) devolvió HTTP {StatusCode}.", feedUrl, (int)response.StatusCode);
                    continue;
                }

                var xmlContent = await response.Content.ReadAsStringAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(xmlContent))
                    continue;

                var xdoc = XDocument.Parse(xmlContent);
                var feedCount = 0;
                foreach (var item in xdoc.Descendants("item"))
                {
                    var title = item.Element("title")?.Value?.Trim() ?? string.Empty;
                    var link = item.Element("link")?.Value?.Trim() ?? string.Empty;
                    var description = item.Element("description")?.Value?.Trim() ?? string.Empty;
                    var pubDateRaw = item.Element("pubDate")?.Value?.Trim() ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link))
                        continue;

                    var (sourceName, inferredCompany) = ParseRssSourceAndCompany(link, title);
                    var publishedAt = TryParseRssDate(pubDateRaw) ?? DateTime.UtcNow.AddDays(-1);
                    var isRemote = $"{title} {description}".Contains("remoto", StringComparison.OrdinalIgnoreCase);

                    results.Add(new RawJobCandidate
                    {
                        ExternalId = $"colrss:{ComputeShortHash(NormalizeUrlKey(link))}",
                        Title = title,
                        Company = inferredCompany,
                        Source = sourceName,
                        JobUrl = link,
                        RawDescriptionHtml = string.IsNullOrWhiteSpace(description) ? title : description,
                        LocationTag = isRemote ? "Remoto | Colombia" : "Colombia",
                        Countries = ["Colombia"],
                        Tags = ["Colombia"],
                        IsRemote = isRemote,
                        IsColombia = true,
                        IsSpanishSource = true,
                        PublishedAt = publishedAt
                    });
                    feedCount++;
                }

                Console.WriteLine($"[LEADHUNTER-RSS] StatusCode={(int)response.StatusCode} | Items={feedCount}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Error al consultar feed RSS Colombia ({Url}).", feedUrl);
            }
        }

        return results;
    }

    private async Task<List<RawJobCandidate>> ScrapeGetOnBoardAllAsync(CancellationToken cancellationToken)
    {
        var tasks = GetOnBoardQueries
            .Select(q => FetchRawFromGetOnBoardAsync(q, cancellationToken))
            .ToList();

        await Task.WhenAll(tasks);

        var all = new List<RawJobCandidate>();
        foreach (var task in tasks)
        {
            all.AddRange(await task);
        }

        return all;
    }

    private async Task<List<RawJobCandidate>> FetchRawFromGetOnBoardAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var results = new List<RawJobCandidate>();

        try
        {
            var url = $"{GetOnBoardSearchBaseUrl}?query={Uri.EscapeDataString(query)}&per_page=20&expand[]=company";
            var client = _httpClientFactory.CreateClient(HttpClientName);

            using var response = await client.GetAsync(url, cancellationToken);
            var statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[LEADHUNTER-GOB] query='{query}' | StatusCode={statusCode} | RawItems=0");
                _logger.LogWarning(
                    "Get on Board API (query={Query}) devolvió {StatusCode}.",
                    query,
                    statusCode);
                return results;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("data", out var dataElement) ||
                dataElement.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine($"[LEADHUNTER-GOB] query='{query}' | StatusCode={statusCode} | RawItems=0 (sin nodo 'data')");
                return results;
            }

            var rawCount = dataElement.GetArrayLength();
            Console.WriteLine($"[LEADHUNTER-GOB] query='{query}' | StatusCode={statusCode} | RawItems={rawCount}");
            _logger.LogInformation("[LEADHUNTER-GOB] query={Query} StatusCode={StatusCode} RawItems={RawItems}", query, statusCode, rawCount);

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

                var remoteModality = GetString(attrs, "remote_modality");
                var remoteZone = GetString(attrs, "remote_zone");
                var countries = GetStringArray(attrs, "countries");
                var locationJoined = $"{title} {remoteZone} {string.Join(' ', countries)}";

                var isRemote =
                    GetBool(attrs, "remote") ||
                    remoteModality.Contains("remote", StringComparison.OrdinalIgnoreCase) ||
                    countries.Any(c =>
                        c.Contains("remote", StringComparison.OrdinalIgnoreCase) ||
                        c.Contains("remoto", StringComparison.OrdinalIgnoreCase)) ||
                    title.Contains("remoto", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("remote", StringComparison.OrdinalIgnoreCase);

                var isColombia =
                    countries.Any(c => c.Contains("colombia", StringComparison.OrdinalIgnoreCase)) ||
                    locationJoined.Contains("colombia", StringComparison.OrdinalIgnoreCase) ||
                    locationJoined.Contains("medellín", StringComparison.OrdinalIgnoreCase) ||
                    locationJoined.Contains("medellin", StringComparison.OrdinalIgnoreCase) ||
                    locationJoined.Contains("bogotá", StringComparison.OrdinalIgnoreCase) ||
                    locationJoined.Contains("bogota", StringComparison.OrdinalIgnoreCase);

                var isLatam =
                    isColombia ||
                    locationJoined.Contains("latam", StringComparison.OrdinalIgnoreCase) ||
                    locationJoined.Contains("latinoamérica", StringComparison.OrdinalIgnoreCase) ||
                    locationJoined.Contains("latinoamerica", StringComparison.OrdinalIgnoreCase);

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
                    IsLatam = isLatam,
                    IsGetOnBoard = true,
                    IsSpanishSource = true,
                    HasFullDetail = true,
                    PublishedAt = TryParseUnixTimestamp(attrs, "published_at")
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.WriteLine($"[LEADHUNTER-GOB] query='{query}' | ERROR={ex.Message}");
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
            var statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[LEADHUNTER-REMOTIVE] StatusCode={statusCode} | RawItems=0");
                _logger.LogWarning("Remotive API devolvió {StatusCode}.", statusCode);
                return results;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("jobs", out var jobsElement) ||
                jobsElement.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            Console.WriteLine($"[LEADHUNTER-REMOTIVE] StatusCode={statusCode} | RawItems={jobsElement.GetArrayLength()}");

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
                    IsLatam = RemotiveAllowedLocationRegex.IsMatch(location),
                    IsRemotiveFallback = true,
                    IsSpanishSource = false,
                    HasFullDetail = true,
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
                    IsSpanishSource = false,
                    HasFullDetail = true,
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

    private static (string Source, string Company) ParseRssSourceAndCompany(string url, string title)
    {
        var source = "RSS Colombia";
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var host = uri.Host.ToLowerInvariant();
            if (host.Contains("magneto365")) source = "Magneto365";
            else if (host.Contains("elempleo")) source = "ElEmpleo";
            else if (host.Contains("linkedin")) source = "LinkedIn CO";
            else if (host.Contains("computrabajo")) source = "Computrabajo CO";
        }

        var company = source;
        var pipeParts = title.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (pipeParts.Length >= 2)
        {
            var beforePipe = pipeParts[0].Trim();
            var dashParts = beforePipe.Split(" - ", StringSplitOptions.RemoveEmptyEntries);
            if (dashParts.Length >= 2)
            {
                company = dashParts[^1].Trim();
            }
        }

        return (source, Truncate(company, 200));
    }

    private static DateTime? ParseSpanishRelativeDate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var lower = text.Trim().ToLowerInvariant();
        if (lower.Contains("hoy") || lower.Contains("ahora"))
            return DateTime.UtcNow;

        if (lower.Contains("ayer"))
            return DateTime.UtcNow.AddDays(-1);

        var match = RelativeTimeRegex.Match(lower);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var amount))
            return null;

        var unit = match.Groups[2].Value;
        if (unit.StartsWith("minuto")) return DateTime.UtcNow.AddMinutes(-amount);
        if (unit.StartsWith("hora")) return DateTime.UtcNow.AddHours(-amount);
        if (unit.StartsWith("d")) return DateTime.UtcNow.AddDays(-amount);
        if (unit.StartsWith("semana")) return DateTime.UtcNow.AddDays(-amount * 7);

        return null;
    }

    private static DateTime? TryParseRssDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dtoInv))
            return dtoInv.UtcDateTime;

        if (DateTimeOffset.TryParse(value, SpanishCulture, DateTimeStyles.AllowWhiteSpaces, out var dtoEs))
            return dtoEs.UtcDateTime;

        return null;
    }

    private static bool RequiresExcludingEnglish(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        if (EnglishNotRequiredRegex.IsMatch(text))
            return false;

        return EnglishRequiredRegex.IsMatch(text);
    }

    private static bool IsSpanishFriendly(string title, string cleanDescription)
    {
        var sample = cleanDescription.Length > 1200 ? cleanDescription[..1200] : cleanDescription;
        return SpanishIndicatorsRegex.Matches($"{title} {sample}").Count >= 2;
    }

    private static bool MatchesRoleOrStack(string title, List<string> tags, string cleanDescription)
    {
        if (DevRoleTitleRegex.IsMatch(title))
            return true;

        if (StackKeywordsRegex.IsMatch(title))
            return true;

        if (tags.Count > 0 && StackKeywordsRegex.IsMatch(string.Join(' ', tags)))
            return true;

        return StackKeywordsRegex.IsMatch(cleanDescription);
    }

    private static int ComputePriority(
        string title,
        string location,
        string cleanDescription,
        bool isColombia,
        bool isRemote,
        bool isSpanishSource,
        bool hasFullDetail)
    {
        var score = 0;

        if (isColombia)
            score += 5;
        else if (isRemote)
            score += 2;

        if (isSpanishSource)
            score += 4;

        if (hasFullDetail)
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

        var cleaned = url.Trim();
        var hashIdx = cleaned.IndexOf('#');
        if (hashIdx >= 0)
            cleaned = cleaned[..hashIdx];

        return cleaned.TrimEnd('/').ToLowerInvariant();
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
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
        public string RawDescriptionHtml { get; set; } = string.Empty;
        public string ExtraHtmlForEmail { get; init; } = string.Empty;
        public string LocationTag { get; init; } = string.Empty;
        public List<string> Countries { get; init; } = [];
        public List<string> Tags { get; init; } = [];
        public bool IsRemote { get; init; }
        public bool IsColombia { get; init; }
        public bool IsLatam { get; init; }
        public bool IsGetOnBoard { get; init; }
        public bool IsRemotiveFallback { get; init; }
        public bool IsSpanishSource { get; init; }
        public bool HasFullDetail { get; set; }
        public DateTime? PublishedAt { get; init; }
    }

    private sealed record RankedScrapedJob(ScrapedJobDto Job, int Priority);
}
