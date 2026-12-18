using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TRG2._0_VNET.DTOs.Agent;

namespace TRG2._0_VNET.Services.Agente;

// Política determinista: prepara el intervalo antes de llamar al modelo
// y fija los valores de los parámetros después de recibir su respuesta.
internal static class TemporalRequestPolicy
{
    internal const string ClarificationIntent = "Aclarar periodo temporal";
    internal const string ClarificationMessage =
        "Indica un solo periodo: hoy, ayer, esta semana, semana pasada, " +
        "este mes, mes pasado, últimos 30 días, este año o año pasado.";

    private static readonly Lazy<TimeZoneInfo> BusinessZone = new(() =>
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Mexico_City");
        }
        catch (TimeZoneNotFoundException)
        {
            // Identificador equivalente para instalaciones Windows
            // que no resuelven nombres IANA.
            return TimeZoneInfo.FindSystemTimeZoneById(
                "Central Standard Time (Mexico)");
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById(
                "Central Standard Time (Mexico)");
        }
    });

    // Hipótesis de esta versión de desarrollo:
    // las columnas datetime almacenan hora local de Ciudad de México.
    // Si almacenan UTC, se necesita convertir también los límites
    // a UTC y admitir parámetros DateTime con hora.
    internal static DateOnly GetBusinessToday()
    {
        var now = TimeZoneInfo.ConvertTime(
            DateTimeOffset.UtcNow, BusinessZone.Value);
        return DateOnly.FromDateTime(now.DateTime);
    }

    internal static bool IsSameDomain(
        string domain,
        ConversationContextDto? conversation)
    {
        return conversation is not null &&
            string.Equals(domain, conversation.Domain,
                StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsReservedParameter(string name)
    {
        var canonical = name.StartsWith("@", StringComparison.Ordinal)
            ? name[1..] : name;

        return canonical.Equals("desde", StringComparison.OrdinalIgnoreCase)
            || canonical.Equals("hasta", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool PreviousUsesDates(ConversationContextDto? conversation)
    {
        return conversation?.Parameters?.Keys.Any(IsReservedParameter) == true;
    }

    internal static TemporalRangeDto Resolve(
        string domain,
        string question,
        ConversationContextDto? conversation,
        DateOnly today)
    {
        var current = TemporalRangeService.Resolve(question, today);
        var text = Normalize(question);

        // No se combinan periodos ni se interpretan negaciones,
        // fechas explícitas, rangos abiertos o comparaciones temporales.
        if (current.Status == "clarification" ||
            ContainsExplicitOrUnsupportedPeriod(text, question))
        {
            return Clarification();
        }

        if (current.Status == "resolved")
        {
            if (domain != "inventario" &&
                domain != "movimientos" &&
                domain != "movimientos_equipos")
            {
                return Clarification();
            }

            if (Regex.IsMatch(text,
                @"\b(?:desde|hasta|entre|excepto|salvo|antes de|despues de|comparar|comparacion)\b",
                RegexOptions.CultureInvariant))
            {
                return Clarification();
            }

            if (Regex.IsMatch(text,
                @"\b(?:no|ni)\s+(?:(?:fue|fueron|ocurrio|ocurrieron|se registro|se registraron)\s+)?(?:hoy|ayer|este mes|esta semana|el mes pasado|la semana pasada|este ano|el ano pasado)\b",
                RegexOptions.CultureInvariant))
            {
                return Clarification();
            }

            return current;
        }

        // Evita convertir periodos todavía no reconocidos en conteos
        // de todo el historial. Es una detección conservadora, no NLU completa.
        if (Regex.IsMatch(text,
            @"\b(?:dias?|semanas?|mes(?:es)?|anos?|trimestres?|semestres?|quincenas?)\b",
            RegexOptions.CultureInvariant))
        {
            return Clarification();
        }

        if (IsSameDomain(domain, conversation) &&
            PreviousUsesDates(conversation))
        {
            // Una solicitud global explícita no hereda fechas.
            if (Regex.IsMatch(text,
                @"\b(?:sin (?:filtro de fecha|limite temporal|restriccion temporal)|todo el historial|todo el inventario|todos los movimientos|toda la base de datos)\b",
                RegexOptions.CultureInvariant))
            {
                return current;
            }

            // Reutilizar los límites efectivos de la última consulta exitosa,
            // no recalcular "este mes" ni interpretar fechas del modelo.
            if (Regex.IsMatch(text,
                @"\b(?:de ellos|de ellas|de esos|de esas|de estos|de estas|de los anteriores|de las anteriores|del mismo periodo|en ese periodo|en el mismo periodo)\b",
                RegexOptions.CultureInvariant))
            {
                if (TryReadPreviousRange(conversation!, out var inherited))
                    return inherited;

                return Clarification();
            }

            // "¿Y las reasignaciones?" es ambiguo después de consultar
            // un intervalo. Solicitar aclaración en lugar de imponerlo.
            if (text.StartsWith("y ", StringComparison.Ordinal))
                return Clarification();
        }

        return current;
    }

    // Se ejecuta DESPUÉS del normalizador existente.
    // Nunca confía en las fechas suministradas por el LLM.
    internal static bool TryBindParameters(
        TemporalRangeDto range,
        IReadOnlyDictionary<string, JsonElement> modelParameters,
        out Dictionary<string, JsonElement> bound)
    {
        bound = new Dictionary<string, JsonElement>(
            StringComparer.OrdinalIgnoreCase);

        bool resolved = range.Status == "resolved";

        if (!resolved && range.Status != "not_detected")
            return false;

        foreach (var item in modelParameters)
        {
            if (IsReservedParameter(item.Key))
            {
                // Una consulta sin periodo autorizado no puede inventarlo.
                if (!resolved)
                    return false;

                // Se descarta siempre el valor propuesto por el modelo.
                continue;
            }

            if (!bound.TryAdd(item.Key, item.Value.Clone()))
                return false;
        }

        if (!resolved)
            return true;

        if (range.StartInclusive is not DateOnly from ||
            range.EndExclusive is not DateOnly to ||
            from < new DateOnly(1753, 1, 1) ||
            from >= to)
        {
            return false;
        }

        bound.Add("@desde", JsonSerializer.SerializeToElement(
            from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

        bound.Add("@hasta", JsonSerializer.SerializeToElement(
            to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

        // SqlValidator exigirá que ambos aparezcan exactamente
        // una vez en el WHERE y que coincidan con la columna autorizada.
        return true;
    }

    private static bool TryReadPreviousRange(
        ConversationContextDto conversation,
        out TemporalRangeDto range)
    {
        range = new TemporalRangeDto
        {
            Status = "not_detected"
        };

        if (conversation.Parameters is null)
            return false;

        DateOnly? from = null;
        DateOnly? to = null;

        foreach (var item in conversation.Parameters)
        {
            if (!IsReservedParameter(item.Key))
                continue;

            if (item.Value.ValueKind != JsonValueKind.String ||
                !DateOnly.TryParseExact(
                    item.Value.GetString(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date))
            {
                return false;
            }

            var canonical = item.Key.StartsWith("@", StringComparison.Ordinal)
                ? item.Key[1..] : item.Key;

            if (canonical.Equals("desde", StringComparison.OrdinalIgnoreCase))
            {
                if (from.HasValue)
                    return false;
                from = date;
            }
            else
            {
                if (to.HasValue)
                    return false;
                to = date;
            }
        }

        if (from is not DateOnly start ||
            to is not DateOnly end ||
            start < new DateOnly(1753, 1, 1) ||
            start >= end)
        {
            return false;
        }

        range = new TemporalRangeDto
        {
            Status = "resolved",
            StartInclusive = start,
            EndExclusive = end,
            Label = "periodo de la consulta anterior"
        };

        return true;
    }

    private static bool ContainsExplicitOrUnsupportedPeriod(
        string normalized,
        string original)
    {
        // "últimos 30 días" sí está soportado por TemporalRangeService.
        // Otras duraciones y los nombres de meses se aplazan.
        string remaining = Regex.Replace(normalized,
            @"\bultimos 30 dias\b", " ");

        return Regex.IsMatch(remaining,
                @"\b(?:anteayer|anoche|manana|enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre|trimestres?|semestres?|quincenas?|fin de semana|hace \d+|proxim[oa]s? (?:\d+ )?(?:dias?|semanas?|mes(?:es)?|anos?)|ultim[oa]s? (?:\d+ )?(?:dias?|semanas?|mes(?:es)?|anos?)|(?:en|durante|del|de|ano) (?:19|20)\d{2})\b",
                RegexOptions.CultureInvariant)
            || Regex.IsMatch(original,
                @"\b\d{1,2}[/.-]\d{1,2}(?:[/.-]\d{2,4})?\b",
                RegexOptions.CultureInvariant);
    }

    private static TemporalRangeDto Clarification() =>
        new() { Status = "clarification" };

    private static string Normalize(string value)
    {
        var builder = new StringBuilder();

        foreach (char character in value.ToLowerInvariant()
                     .Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return Regex.Replace(builder.ToString(),
            @"[^\p{L}\p{Nd}]+", " ").Trim();
    }
}
