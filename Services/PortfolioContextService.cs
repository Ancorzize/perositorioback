using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PortafolioApi.Data;

namespace PortafolioApi.Services;

public class PortfolioContextService : IPortfolioContextService
{
    public const string CacheKey = "PortfolioContextCache";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(12);

    private readonly PortafolioDbContext _context;
    private readonly IMemoryCache _cache;

    public PortfolioContextService(PortafolioDbContext context, IMemoryCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<string> GetContextAsync(CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(CacheKey, out string? cachedContext) && !string.IsNullOrWhiteSpace(cachedContext))
        {
            return cachedContext;
        }

        var contextText = await BuildCompactContextAsync(cancellationToken);

        _cache.Set(CacheKey, contextText, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = CacheDuration
        });

        return contextText;
    }

    public void InvalidateCache()
    {
        _cache.Remove(CacheKey);
    }

    private async Task<string> BuildCompactContextAsync(CancellationToken cancellationToken)
    {
        var datos = await _context.DatosPersonales
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var experiencias = await _context.ExperienciasLaborales
            .AsNoTracking()
            .OrderBy(x => x.Orden)
            .ThenByDescending(x => x.FechaInicio)
            .ToListAsync(cancellationToken);

        var estudios = await _context.Estudios
            .AsNoTracking()
            .OrderBy(x => x.Orden)
            .ThenByDescending(x => x.FechaFin)
            .ToListAsync(cancellationToken);

        var tecnologias = await _context.Tecnologias
            .AsNoTracking()
            .OrderBy(x => x.Orden)
            .ToListAsync(cancellationToken);

        var redes = await _context.RedesSociales
            .AsNoTracking()
            .OrderBy(x => x.Orden)
            .ToListAsync(cancellationToken);

        var proyectos = await _context.Proyectos
            .AsNoTracking()
            .OrderBy(x => x.Orden)
            .ThenByDescending(x => x.Destacado)
            .Select(x => new
            {
                x.Nombre,
                x.Descripcion,
                x.Fecha,
                x.UrlDemo,
                x.UrlRepositorio,
                x.Destacado
            })
            .ToListAsync(cancellationToken);

        var sb = new StringBuilder();

        if (datos is not null)
        {
            var nombreCompleto = Clean($"{datos.Nombre} {datos.Apellidos}");
            var perfilParts = JoinNonEmpty("|", nombreCompleto, datos.Profesion, datos.Ubicacion);
            if (!string.IsNullOrEmpty(perfilParts))
                sb.AppendLine($"PERFIL: {perfilParts}");

            var contactoParts = JoinNonEmpty("|", datos.Correo, datos.Telefono);
            if (!string.IsNullOrEmpty(contactoParts))
                sb.AppendLine($"CONTACTO: {contactoParts}");

            var sobreMi = Clean(datos.SobreMi);
            if (!string.IsNullOrEmpty(sobreMi))
                sb.AppendLine($"RESUMEN: {sobreMi}");
        }

        if (redes.Count > 0)
        {
            var redesItems = redes
                .Select(r =>
                {
                    var nombre = Clean(r.Nombre);
                    var url = Clean(r.Url);
                    var usuario = Clean(r.Usuario);
                    if (string.IsNullOrEmpty(url) && string.IsNullOrEmpty(usuario))
                        return string.Empty;

                    var detalle = !string.IsNullOrEmpty(url) ? url : usuario;
                    return string.IsNullOrEmpty(nombre) ? detalle : $"{nombre}: {detalle}";
                })
                .Where(x => !string.IsNullOrEmpty(x));

            var redesLine = string.Join(" | ", redesItems);
            if (!string.IsNullOrEmpty(redesLine))
                sb.AppendLine($"REDES: {redesLine}");
        }

        if (experiencias.Count > 0)
        {
            sb.AppendLine("EXPERIENCIA:");
            foreach (var exp in experiencias)
            {
                var periodo = exp.Actualmente || !exp.FechaFin.HasValue
                    ? $"{exp.FechaInicio:yyyy-MM} a Actualidad"
                    : $"{exp.FechaInicio:yyyy-MM} a {exp.FechaFin.Value:yyyy-MM}";

                var line = JoinNonEmpty(" | ", exp.Cargo, exp.Empresa, periodo, exp.Ubicacion, exp.Descripcion);
                if (!string.IsNullOrEmpty(line))
                    sb.AppendLine($"- {line}");
            }
        }

        if (tecnologias.Count > 0)
        {
            sb.AppendLine("HABILIDADES:");
            var grupos = tecnologias
                .GroupBy(t => string.IsNullOrWhiteSpace(t.Tipo) ? "Otras" : Clean(t.Tipo))
                .OrderBy(g => g.Min(t => t.Orden));

            foreach (var grupo in grupos)
            {
                var items = grupo
                    .Select(t =>
                    {
                        var nombre = Clean(t.Nombre);
                        if (string.IsNullOrEmpty(nombre)) return string.Empty;

                        var nivel = Clean(t.Nivel);
                        return string.IsNullOrEmpty(nivel) ? nombre : $"{nombre}({nivel})";
                    })
                    .Where(x => !string.IsNullOrEmpty(x));

                var joined = string.Join(", ", items);
                if (!string.IsNullOrEmpty(joined))
                    sb.AppendLine($"- {grupo.Key}: {joined}");
            }
        }

        if (estudios.Count > 0)
        {
            sb.AppendLine("EDUCACION:");
            foreach (var est in estudios)
            {
                string? fecha = null;
                if (est.FechaInicio.HasValue && est.Actualmente)
                    fecha = $"{est.FechaInicio.Value.Year}-Actualidad";
                else if (est.FechaInicio.HasValue && est.FechaFin.HasValue)
                    fecha = est.FechaInicio.Value.Year == est.FechaFin.Value.Year
                        ? est.FechaFin.Value.Year.ToString()
                        : $"{est.FechaInicio.Value.Year}-{est.FechaFin.Value.Year}";
                else if (est.FechaFin.HasValue)
                    fecha = est.FechaFin.Value.Year.ToString();
                else if (est.Actualmente)
                    fecha = "En curso";

                var line = JoinNonEmpty(" | ", est.Titulo, est.Institucion, fecha, est.Descripcion);
                if (!string.IsNullOrEmpty(line))
                    sb.AppendLine($"- {line}");
            }
        }

        if (proyectos.Count > 0)
        {
            sb.AppendLine("PROYECTOS:");
            foreach (var proy in proyectos)
            {
                var fecha = proy.Fecha.HasValue ? proy.Fecha.Value.Year.ToString() : null;
                var demo = !string.IsNullOrWhiteSpace(proy.UrlDemo) ? $"Demo: {Clean(proy.UrlDemo)}" : null;
                var repo = !string.IsNullOrWhiteSpace(proy.UrlRepositorio) ? $"Repo: {Clean(proy.UrlRepositorio)}" : null;

                var line = JoinNonEmpty(" | ", proy.Nombre, fecha, proy.Descripcion, demo, repo);
                if (!string.IsNullOrEmpty(line))
                    sb.AppendLine($"- {line}");
            }
        }

        return sb.ToString().Trim();
    }

    private static string JoinNonEmpty(string separator, params string?[] values)
    {
        return string.Join(separator, values.Select(Clean).Where(v => !string.IsNullOrEmpty(v)));
    }

    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return Regex.Replace(value.Trim(), @"\s+", " ");
    }
}
