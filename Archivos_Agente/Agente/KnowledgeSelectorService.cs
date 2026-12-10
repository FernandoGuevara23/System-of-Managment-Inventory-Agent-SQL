using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TRG2._0_VNET.Services.Agente;

public class KnowledgeSelectorService
{
    private readonly IWebHostEnvironment _environment;

    private static readonly JsonSerializerOptions
        JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

    public KnowledgeSelectorService(
        IWebHostEnvironment environment)
    {
        _environment = environment;
    }

    // Representa una entrada del catálogo.
    public class KnowledgeDomain
    {
        public string Id { get; set; } = string.Empty;

        public string View { get; set; } = string.Empty;

        public string KnowledgeFile { get; set; }
            = string.Empty;

        public List<string> Keywords { get; set; }
            = new();
    }

    // 1. Recuperar el catálogo de conocimiento.
    public async Task<List<KnowledgeDomain>> GetCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        string path = Path.Combine(
            _environment.ContentRootPath,
            "Knowledge",
            "catalog.json"
        );

        string json = await File.ReadAllTextAsync(
            path,
            cancellationToken
        );

        var catalog =
            JsonSerializer.Deserialize<List<KnowledgeDomain>>(
                json,
                JsonOptions
            );

        return catalog
            ?? throw new InvalidOperationException(
                "Catálogo de conocimiento inválido."
            );
    }

    // 2. Seleccionar los dominios relevantes.
    public async Task<List<KnowledgeDomain>> SelectAsync(
        string question,
        string? previousDomain = null,
        CancellationToken cancellationToken = default)
    {
        var catalog = await GetCatalogAsync(
            cancellationToken
        );

        string normalizedQuestion = Normalize(question);

        // Buscar coincidencias explícitas.
        var matches = catalog
            .Where(domain => domain.Keywords.Any(
                keyword => ContainsPhrase(
                    normalizedQuestion,
                    keyword
                )
            ))
            .ToList();

        if (matches.Count > 0)
        {
            return matches;
        }

        // Detectar referencias conversacionales.
        string[] references =
        {
            "de ellos",
            "de esos",
            "de esas",
            "los anteriores",
            "las anteriores",
            "cuantos son",
            "cuantas son",
            "y cuantos",
            "y cuantas",
            "por marca",
            "por accion"
        };

        bool isFollowUp = references.Any(
            reference => ContainsPhrase(
                normalizedQuestion,
                reference
            )
        );

        // Recuperar el dominio anterior si corresponde.
        if (isFollowUp &&
            !string.IsNullOrWhiteSpace(previousDomain))
        {
            var previous = catalog.FirstOrDefault(
                domain => domain.Id.Equals(
                    previousDomain,
                    StringComparison.OrdinalIgnoreCase
                )
            );

            if (previous is not null)
            {
                return new List<KnowledgeDomain>
                {
                    previous
                };
            }
        }

        // Identificar preguntas generales del inventario.
        string[] inventoryTerms =
        {
            "equipo",
            "equipos",
            "marca",
            "modelo",
            "departamento",
            "proyecto",
            "ubicacion",
            "inventario"
        };

        bool isInventory = inventoryTerms.Any(
            term => ContainsPhrase(
                normalizedQuestion,
                term
            )
        );

        if (isInventory)
        {
            return catalog
                .Where(domain => domain.Id == "inventario")
                .ToList();
        }

        // No inventar un dominio cuando no existe coincidencia.
        return new List<KnowledgeDomain>();
    }

    // 3. Comparar palabras o frases completas.
    private static bool ContainsPhrase(
        string normalizedText,
        string phrase)
    {
        string normalizedPhrase = Normalize(phrase);

        if (string.IsNullOrWhiteSpace(normalizedPhrase))
            return false;

        return $" {normalizedText} ".Contains(
            $" {normalizedPhrase} ",
            StringComparison.Ordinal
        );
    }

    // 4. Normalizar texto para mejorar las coincidencias.
    private static string Normalize(string text)
    {
        string decomposed = text
            .ToLowerInvariant()
            .Normalize(NormalizationForm.FormD);

        var builder = new StringBuilder();

        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        string normalized = builder
            .ToString()
            .Normalize(NormalizationForm.FormC);

        return Regex.Replace(
            normalized,
            @"[^\p{L}\p{Nd}]+",
            " "
        ).Trim();
    }
}