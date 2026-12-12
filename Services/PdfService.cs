using System.Text.RegularExpressions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using PortafolioApi.DTOs.Estudios;
using PortafolioApi.DTOs.ExperienciaLaboral;
using PortafolioApi.DTOs.HojaVida;
using PortafolioApi.DTOs.RedesSociales;
using PortafolioApi.DTOs.Tecnologias;

public class PdfService : IPdfService
{
    private const string PrimaryDark = "#0F172A";
    private const string HeaderSubtle = "#CBD5E1";
    private const string HeaderAccent = "#93C5FD";
    private const string Accent = "#2563EB";
    private const string AccentDark = "#1D4ED8";
    private const string AccentLight = "#EFF6FF";
    private const string AccentBorder = "#BFDBFE";
    private const string TextMain = "#1E293B";
    private const string TextMuted = "#475569";
    private const string TextSubtle = "#64748B";
    private const string Surface = "#F8FAFC";
    private const string BadgeNeutral = "#F1F5F9";
    private const string Divider = "#E2E8F0";

    private static readonly string[] Meses =
    [
        "Ene", "Feb", "Mar", "Abr", "May", "Jun",
        "Jul", "Ago", "Sep", "Oct", "Nov", "Dic"
    ];

    public byte[] GenerarPdfHojaVida(HojaVidaResponseDto data)
    {
        var datos = data.DatosPersonales;
        var nombreCompleto = $"{datos?.Nombre} {datos?.Apellidos}".Trim();
        var profesion = datos?.Profesion?.Trim() ?? string.Empty;

        var foto = data.Fotos?
            .OrderByDescending(f => f.Principal)
            .ThenBy(f => f.Orden)
            .FirstOrDefault();

        var redes = (data.Redes ?? [])
            .OrderBy(r => r.Orden)
            .ToList();

        var experiencias = (data.Experiencias ?? [])
            .OrderBy(e => e.Orden)
            .ThenByDescending(e => e.FechaInicio)
            .ToList();

        var estudios = (data.Estudios ?? [])
            .OrderBy(e => e.Orden)
            .ThenByDescending(e => e.FechaFin)
            .ToList();

        var tecnologiasPorTipo = (data.Tecnologias ?? [])
            .OrderBy(t => t.Orden)
            .GroupBy(t => string.IsNullOrWhiteSpace(t.Tipo) ? "Otras" : t.Tipo.Trim())
            .OrderBy(g => g.Min(t => t.Orden))
            .ToList();

        var footerLabel = string.IsNullOrWhiteSpace(profesion)
            ? nombreCompleto
            : $"{nombreCompleto}  •  {profesion}";

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.MarginTop(24);
                page.MarginBottom(20);
                page.MarginHorizontal(28);
                page.PageColor(Colors.White);

                page.DefaultTextStyle(x =>
                    x.FontSize(9.2f)
                     .FontFamily("Lato")
                     .FontColor(TextMain));

                page.Content().Column(col =>
                {
                    col.Spacing(14);

                    // ==========================================
                    // ENCABEZADO EJECUTIVO
                    // ==========================================
                    col.Item().Element(c => RenderEncabezado(c, datos, foto?.ContenidoBase64, redes));

                    // ==========================================
                    // PERFIL PROFESIONAL
                    // ==========================================
                    if (!string.IsNullOrWhiteSpace(datos?.SobreMi))
                    {
                        col.Item().Column(sec =>
                        {
                            sec.Spacing(7);
                            RenderTituloSeccion(sec, "Perfil Profesional");

                            sec.Item()
                                .Background(Surface)
                                .BorderLeft(3)
                                .BorderColor(Accent)
                                .PaddingVertical(9)
                                .PaddingHorizontal(12)
                                .Text(text =>
                                {
                                    text.Justify();
                                    text.Span(datos.SobreMi.Trim())
                                        .FontSize(9.2f)
                                        .LineHeight(1.42f)
                                        .FontColor(TextMain);
                                });
                        });
                    }

                    // ==========================================
                    // EXPERIENCIA LABORAL
                    // ==========================================
                    if (experiencias.Count > 0)
                    {
                        col.Item().Column(sec =>
                        {
                            sec.Spacing(10);
                            RenderTituloSeccion(sec, "Experiencia Laboral");

                            foreach (var exp in experiencias)
                            {
                                sec.Item()
                                    .EnsureSpace(90)
                                    .Element(c => RenderExperiencia(c, exp));
                            }
                        });
                    }

                    // ==========================================
                    // HABILIDADES Y TECNOLOGÍAS
                    // ==========================================
                    if (tecnologiasPorTipo.Count > 0)
                    {
                        col.Item().Column(sec =>
                        {
                            sec.Spacing(8);
                            RenderTituloSeccion(sec, "Habilidades y Tecnologías", "Azul: Avanzado  •  Gris: Intermedio");

                            foreach (var grupo in tecnologiasPorTipo)
                            {
                                sec.Item()
                                    .ShowEntire()
                                    .Element(c => RenderGrupoTecnologias(c, grupo.Key, grupo.ToList()));
                            }
                        });
                    }

                    // ==========================================
                    // EDUCACIÓN Y CERTIFICACIONES
                    // ==========================================
                    if (estudios.Count > 0)
                    {
                        col.Item().Column(sec =>
                        {
                            sec.Spacing(6);
                            RenderTituloSeccion(sec, "Educación y Certificaciones");

                            for (var i = 0; i < estudios.Count; i++)
                            {
                                var esUltimo = i == estudios.Count - 1;
                                var est = estudios[i];

                                sec.Item()
                                    .ShowEntire()
                                    .Element(c => RenderEstudio(c, est, esUltimo));
                            }
                        });
                    }
                });

                page.Footer().PaddingTop(8).Column(footer =>
                {
                    footer.Item().LineHorizontal(0.5f).LineColor(Divider);
                    footer.Item().PaddingTop(5).Row(row =>
                    {
                        row.RelativeItem()
                            .Text(footerLabel)
                            .FontSize(7.8f)
                            .FontColor(TextSubtle);

                        row.AutoItem().Text(text =>
                        {
                            text.DefaultTextStyle(x => x.FontSize(7.8f).FontColor(TextSubtle));
                            text.Span("Página ");
                            text.CurrentPageNumber();
                            text.Span(" de ");
                            text.TotalPages();
                        });
                    });
                });
            });
        });

        return document.GeneratePdf();
    }

    private static void RenderEncabezado(
        IContainer container,
        PortafolioApi.DTOs.DatosPersonales.DatosPersonalesResponseDto? datos,
        string? fotoBase64,
        List<RedSocialResponseDto> redes)
    {
        var imageBytes = ObtenerImagenBase64(fotoBase64);
        var nombreCompleto = $"{datos?.Nombre} {datos?.Apellidos}".Trim();
        var iniciales = ObtenerIniciales(datos?.Nombre, datos?.Apellidos);

        container
            .Background(PrimaryDark)
            .BorderBottom(3.5f)
            .BorderColor(Accent)
            .PaddingVertical(16)
            .PaddingHorizontal(18)
            .Row(row =>
            {
                row.Spacing(16);

                // Foto de perfil
                row.ConstantItem(86).AlignMiddle().Element(photoBox =>
                {
                    photoBox
                        .Width(86)
                        .Height(86)
                        .Background("#1E293B")
                        .Border(1.5f)
                        .BorderColor(Accent)
                        .AlignCenter()
                        .AlignMiddle()
                        .Element(img =>
                        {
                            if (imageBytes != null)
                            {
                                img.Image(imageBytes).FitArea();
                            }
                            else
                            {
                                img.Text(iniciales)
                                    .FontSize(22)
                                    .Bold()
                                    .FontColor(HeaderAccent);
                            }
                        });
                });

                // Información principal y contacto
                row.RelativeItem().AlignMiddle().Column(info =>
                {
                    info.Spacing(3);

                    if (!string.IsNullOrWhiteSpace(nombreCompleto))
                    {
                        info.Item()
                            .Text(nombreCompleto)
                            .FontSize(21)
                            .Bold()
                            .FontColor(Colors.White)
                            .LetterSpacing(0.02f);
                    }

                    if (!string.IsNullOrWhiteSpace(datos?.Profesion))
                    {
                        info.Item()
                            .Text(datos.Profesion.Trim().ToUpperInvariant())
                            .FontSize(10)
                            .SemiBold()
                            .FontColor(HeaderAccent)
                            .LetterSpacing(0.08f);
                    }

                    // Contacto: correo, teléfono, ubicación
                    info.Item().PaddingTop(6).Inlined(inlined =>
                    {
                        inlined.HorizontalSpacing(14);
                        inlined.VerticalSpacing(3);

                        if (!string.IsNullOrWhiteSpace(datos?.Correo))
                        {
                            var correo = datos.Correo.Trim();
                            inlined.Item().Hyperlink($"mailto:{correo}").Text(t =>
                            {
                                t.Span("Correo: ").FontSize(8.3f).SemiBold().FontColor(HeaderAccent);
                                t.Span(correo).FontSize(8.3f).FontColor(Colors.White);
                            });
                        }

                        if (!string.IsNullOrWhiteSpace(datos?.Telefono))
                        {
                            inlined.Item().Text(t =>
                            {
                                t.Span("Tel: ").FontSize(8.3f).SemiBold().FontColor(HeaderAccent);
                                t.Span(datos.Telefono.Trim()).FontSize(8.3f).FontColor(Colors.White);
                            });
                        }

                        if (!string.IsNullOrWhiteSpace(datos?.Ubicacion))
                        {
                            inlined.Item().Text(t =>
                            {
                                t.Span("Ubicación: ").FontSize(8.3f).SemiBold().FontColor(HeaderAccent);
                                t.Span(datos.Ubicacion.Trim()).FontSize(8.3f).FontColor(HeaderSubtle);
                            });
                        }
                    });

                    // Redes sociales clicables
                    if (redes.Count > 0)
                    {
                        info.Item().PaddingTop(5).Inlined(inlined =>
                        {
                            inlined.HorizontalSpacing(6);
                            inlined.VerticalSpacing(4);

                            foreach (var red in redes)
                            {
                                if (string.IsNullOrWhiteSpace(red.Url))
                                    continue;

                                var urlNormalizada = NormalizarUrl(red.Url);
                                var textoVisible = LimpiarUrlParaMostrar(red.Url);
                                var etiqueta = string.IsNullOrWhiteSpace(red.Nombre)
                                    ? textoVisible
                                    : $"{red.Nombre.Trim()} · {textoVisible}";

                                inlined.Item()
                                    .Background("#1E293B")
                                    .Border(0.6f)
                                    .BorderColor("#334155")
                                    .PaddingHorizontal(7)
                                    .PaddingVertical(2.5f)
                                    .Element(chip =>
                                    {
                                        if (urlNormalizada != null)
                                        {
                                            chip.Hyperlink(urlNormalizada)
                                                .Text(etiqueta)
                                                .FontSize(7.8f)
                                                .FontColor(HeaderAccent);
                                        }
                                        else
                                        {
                                            chip.Text(etiqueta)
                                                .FontSize(7.8f)
                                                .FontColor(HeaderSubtle);
                                        }
                                    });
                            }
                        });
                    }
                });
            });
    }

    private static void RenderTituloSeccion(ColumnDescriptor col, string titulo, string? notaDerecha = null)
    {
        col.Item().Column(section =>
        {
            section.Item().Row(row =>
            {
                row.Spacing(7);

                row.AutoItem().AlignMiddle()
                    .Width(4)
                    .Height(14)
                    .Background(Accent);

                row.RelativeItem().AlignMiddle()
                    .Text(titulo.ToUpperInvariant())
                    .FontSize(11)
                    .Bold()
                    .FontColor(PrimaryDark)
                    .LetterSpacing(0.06f);

                if (!string.IsNullOrWhiteSpace(notaDerecha))
                {
                    row.AutoItem().AlignMiddle()
                        .Text(notaDerecha)
                        .FontSize(7.6f)
                        .FontColor(TextSubtle);
                }
            });

            section.Item().PaddingTop(4).LineHorizontal(1).LineColor(Divider);
        });
    }

    private static void RenderExperiencia(IContainer container, ExperienciaLaboralResponseDto exp)
    {
        var rangoFechas = FormatearRangoExperiencia(exp.FechaInicio, exp.FechaFin, exp.Actualmente);
        var puntos = ObtenerPuntosDescripcion(exp.Descripcion);

        container
            .BorderLeft(2.5f)
            .BorderColor(exp.Actualmente ? Accent : "#94A3B8")
            .PaddingLeft(11)
            .PaddingVertical(2)
            .Column(item =>
            {
                item.Spacing(4);

                // Cabecera: Cargo, Empresa, Ubicación y Fechas
                item.Item().Row(row =>
                {
                    row.Spacing(8);

                    row.RelativeItem().Column(left =>
                    {
                        left.Item()
                            .Text(exp.Cargo)
                            .FontSize(10.5f)
                            .Bold()
                            .FontColor(PrimaryDark);

                        left.Item().Text(t =>
                        {
                            t.Span(exp.Empresa)
                                .FontSize(9.2f)
                                .SemiBold()
                                .FontColor(AccentDark);

                            if (!string.IsNullOrWhiteSpace(exp.Ubicacion))
                            {
                                t.Span($"  •  {exp.Ubicacion.Trim()}")
                                    .FontSize(8.5f)
                                    .FontColor(TextSubtle);
                            }
                        });
                    });

                    row.AutoItem().AlignTop()
                        .Background(exp.Actualmente ? AccentLight : BadgeNeutral)
                        .Border(0.6f)
                        .BorderColor(exp.Actualmente ? AccentBorder : Divider)
                        .PaddingHorizontal(8)
                        .PaddingVertical(3)
                        .Text(rangoFechas)
                        .FontSize(8)
                        .SemiBold()
                        .FontColor(exp.Actualmente ? AccentDark : TextMuted);
                });

                // Descripción en viñetas o párrafo
                if (puntos.Count > 1)
                {
                    item.Item().PaddingTop(2).Column(bullets =>
                    {
                        bullets.Spacing(2.5f);

                        foreach (var punto in puntos)
                        {
                            bullets.Item().Row(bRow =>
                            {
                                bRow.ConstantItem(10)
                                    .Text("•")
                                    .FontSize(9)
                                    .Bold()
                                    .FontColor(Accent);

                                bRow.RelativeItem()
                                    .Text(punto)
                                    .FontSize(8.8f)
                                    .LineHeight(1.32f)
                                    .FontColor(TextMuted);
                            });
                        }
                    });
                }
                else if (puntos.Count == 1)
                {
                    item.Item()
                        .PaddingTop(2)
                        .Text(puntos[0])
                        .FontSize(8.8f)
                        .LineHeight(1.35f)
                        .FontColor(TextMuted);
                }
            });
    }

    private static void RenderGrupoTecnologias(
        IContainer container,
        string categoria,
        List<TecnologiaResponseDto> tecnologias)
    {
        container
            .PaddingBottom(4)
            .Row(row =>
            {
                row.Spacing(10);

                row.ConstantItem(102)
                    .PaddingTop(2.5f)
                    .Text(categoria)
                    .FontSize(8.6f)
                    .Bold()
                    .FontColor(PrimaryDark);

                row.RelativeItem().Inlined(inlined =>
                {
                    inlined.HorizontalSpacing(5);
                    inlined.VerticalSpacing(4);

                    foreach (var tech in tecnologias)
                    {
                        var esAvanzado = string.Equals(
                            tech.Nivel?.Trim(),
                            "Avanzado",
                            StringComparison.OrdinalIgnoreCase);

                        inlined.Item()
                            .Background(esAvanzado ? AccentLight : Surface)
                            .Border(0.7f)
                            .BorderColor(esAvanzado ? AccentBorder : Divider)
                            .PaddingHorizontal(7)
                            .PaddingVertical(2.5f)
                            .Text(tech.Nombre)
                            .FontSize(8.3f)
                            .SemiBold()
                            .FontColor(esAvanzado ? AccentDark : TextMuted);
                    }
                });
            });
    }

    private static void RenderEstudio(IContainer container, EstudioResponseDto est, bool esUltimo)
    {
        var fecha = FormatearFechaEstudio(est.FechaInicio, est.FechaFin, est.Actualmente);

        container
            .BorderBottom(esUltimo ? 0 : 0.5f)
            .BorderColor(Divider)
            .PaddingBottom(esUltimo ? 0 : 5)
            .Row(row =>
            {
                row.Spacing(10);

                row.RelativeItem().Column(left =>
                {
                    left.Spacing(1.5f);

                    left.Item()
                        .Text(est.Titulo)
                        .FontSize(9.4f)
                        .Bold()
                        .FontColor(PrimaryDark);

                    left.Item()
                        .Text(est.Institucion)
                        .FontSize(8.5f)
                        .FontColor(TextMuted);

                    if (!string.IsNullOrWhiteSpace(est.Descripcion))
                    {
                        left.Item()
                            .PaddingTop(1)
                            .Text(est.Descripcion.Trim())
                            .FontSize(8.2f)
                            .LineHeight(1.28f)
                            .FontColor(TextSubtle);
                    }
                });

                if (!string.IsNullOrWhiteSpace(fecha))
                {
                    row.AutoItem().AlignMiddle()
                        .Background(BadgeNeutral)
                        .Border(0.5f)
                        .BorderColor(Divider)
                        .PaddingHorizontal(7)
                        .PaddingVertical(2.5f)
                        .Text(fecha)
                        .FontSize(7.8f)
                        .SemiBold()
                        .FontColor(TextMuted);
                }
            });
    }

    private static string FormatearRangoExperiencia(DateTime fechaInicio, DateTime? fechaFin, bool actualmente)
    {
        var inicio = FormatearMesAnio(fechaInicio);

        if (actualmente || !fechaFin.HasValue)
            return $"{inicio} – Actualidad";

        return $"{inicio} – {FormatearMesAnio(fechaFin.Value)}";
    }

    private static string? FormatearFechaEstudio(DateTime? fechaInicio, DateTime? fechaFin, bool actualmente)
    {
        if (fechaInicio.HasValue && actualmente)
            return $"{fechaInicio.Value.Year} – Actualidad";

        if (fechaInicio.HasValue && fechaFin.HasValue)
        {
            return fechaInicio.Value.Year == fechaFin.Value.Year
                ? fechaFin.Value.Year.ToString()
                : $"{fechaInicio.Value.Year} – {fechaFin.Value.Year}";
        }

        if (fechaFin.HasValue)
            return fechaFin.Value.Year.ToString();

        if (actualmente)
            return "En curso";

        return null;
    }

    private static string FormatearMesAnio(DateTime fecha)
    {
        var mes = Meses[Math.Clamp(fecha.Month - 1, 0, 11)];
        return $"{mes} {fecha.Year}";
    }

    private static List<string> ObtenerPuntosDescripcion(string? descripcion)
    {
        if (string.IsNullOrWhiteSpace(descripcion))
            return [];

        var resultado = new List<string>();
        var lineas = descripcion.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var linea in lineas)
        {
            var limpia = linea.Trim().TrimStart('•', '-', '*').Trim();
            if (string.IsNullOrWhiteSpace(limpia))
                continue;

            var oraciones = Regex.Split(limpia, @"(?<=\.)\s+(?=[A-ZÁÉÍÓÚÑ])");
            foreach (var oracion in oraciones)
            {
                var texto = oracion.Trim();
                if (!string.IsNullOrWhiteSpace(texto))
                    resultado.Add(texto);
            }
        }

        return resultado;
    }

    private static string ObtenerIniciales(string? nombre, string? apellidos)
    {
        var primera = string.IsNullOrWhiteSpace(nombre) ? "" : nombre.Trim()[..1];
        var segunda = string.IsNullOrWhiteSpace(apellidos) ? "" : apellidos.Trim()[..1];
        var iniciales = $"{primera}{segunda}".ToUpperInvariant();
        return string.IsNullOrWhiteSpace(iniciales) ? "CV" : iniciales;
    }

    private static string? NormalizarUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        var trimmed = url.Trim();
        var candidate = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"https://{trimmed}";

        return Uri.TryCreate(candidate, UriKind.Absolute, out _) ? candidate : null;
    }

    private static string LimpiarUrlParaMostrar(string url)
    {
        return url.Trim()
            .Replace("https://", "", StringComparison.OrdinalIgnoreCase)
            .Replace("http://", "", StringComparison.OrdinalIgnoreCase)
            .TrimEnd('/');
    }

    private static byte[]? ObtenerImagenBase64(string? contenidoBase64)
    {
        if (string.IsNullOrWhiteSpace(contenidoBase64))
            return null;

        try
        {
            if (contenidoBase64.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
            {
                var parts = contenidoBase64.Split(',');
                if (parts.Length < 2) return null;
                return Convert.FromBase64String(parts[1]);
            }

            return Convert.FromBase64String(contenidoBase64);
        }
        catch
        {
            return null;
        }
    }
}
