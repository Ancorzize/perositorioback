namespace PortafolioApi.Services;

public static class PortfolioCacheKeys
{
    public const string DatosPersonales = "Portfolio_DatosPersonales";
    public const string Experiencias = "Portfolio_Experiencias";
    public const string Estudios = "Portfolio_Estudios";
    public const string Tecnologias = "Portfolio_Tecnologias";
    public const string Redes = "Portfolio_Redes";
    public const string Fotos = "Portfolio_Fotos";
    public const string HojaVidaPdf = "Portfolio_HojaVidaPdf";
    public const string ChatbotContext = PortfolioContextService.CacheKey;

    public static readonly string[] All =
    [
        DatosPersonales,
        Experiencias,
        Estudios,
        Tecnologias,
        Redes,
        Fotos,
        HojaVidaPdf,
        ChatbotContext
    ];
}

public interface IPortfolioCacheService
{
    Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? duration = null);
    void InvalidateAll();
}
