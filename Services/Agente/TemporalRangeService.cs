using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TRG2._0_VNET.DTOs.Agent;

namespace TRG2._0_VNET.Services.Agente;

public static class TemporalRangeService
{
    public static TemporalRangeDto Resolve(
        string question,
        DateOnly today)
    {
        var text = Normalize(question);

        var matches = new List<TemporalRangeDto>();

        var monthStart = new DateOnly(
            today.Year,
            today.Month,
            1
        );

        var yearStart = new DateOnly(
            today.Year,
            1,
            1
        );

        // La semana comienza el lunes.
        var daysFromMonday =
            ((int)today.DayOfWeek + 6) % 7;

        var weekStart = today.AddDays(-daysFromMonday);

        AddIfMatches(
            "hoy",
            today,
            today.AddDays(1),
            "hoy"
        );

        AddIfMatches(
            "ayer",
            today.AddDays(-1),
            today,
            "ayer"
        );

        AddIfMatches(
            "este mes",
            monthStart,
            monthStart.AddMonths(1),
            "este mes",
            "mes actual"
        );

        AddIfMatches(
            "mes pasado",
            monthStart.AddMonths(-1),
            monthStart,
            "mes pasado",
            "mes anterior"
        );

        AddIfMatches(
            "esta semana",
            weekStart,
            weekStart.AddDays(7),
            "esta semana",
            "semana actual"
        );

        AddIfMatches(
            "semana pasada",
            weekStart.AddDays(-7),
            weekStart,
            "semana pasada",
            "semana anterior"
        );

        AddIfMatches(
            "últimos 30 días",
            today.AddDays(-29),
            today.AddDays(1),
            "ultimos 30 dias"
        );

        AddIfMatches(
            "este año",
            yearStart,
            yearStart.AddYears(1),
            "este ano",
            "ano actual"
        );

        AddIfMatches(
            "año pasado",
            yearStart.AddYears(-1),
            yearStart,
            "ano pasado",
            "ano anterior"
        );

        if (matches.Count == 0)
        {
            return new TemporalRangeDto
            {
                Status = "not_detected"
            };
        }

        if (matches.Count > 1)
        {
            return new TemporalRangeDto
            {
                Status = "clarification"
            };
        }

        return matches[0];

        void AddIfMatches(
            string label,
            DateOnly start,
            DateOnly end,
            params string[] phrases)
        {
            var paddedText = $" {text} ";

            bool found = phrases.Any(phrase =>
                paddedText.Contains(
                    $" {phrase} ",
                    StringComparison.Ordinal
                )
            );

            if (!found)
                return;

            matches.Add(new TemporalRangeDto
            {
                Status = "resolved",
                Label = label,
                StartInclusive = start,
                EndExclusive = end
            });
        }
    }

    private static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var normalized = text
            .ToLowerInvariant()
            .Normalize(NormalizationForm.FormD);

        var builder = new StringBuilder();

        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return Regex.Replace(
            builder.ToString(),
            @"[^\p{L}\p{Nd}]+",
            " "
        ).Trim();
    }
}