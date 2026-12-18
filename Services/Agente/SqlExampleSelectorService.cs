using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TRG2._0_VNET.Services.Agente;


public sealed class SqlExampleSelectorService
{
    private readonly IWebHostEnvironment _environment;
    private readonly SqlValidator _validator;

    private const int MaxExamples = 2;
    private const int MaxCatalogEntries = 200;
    private const int MaxCatalogBytes = 256 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public SqlExampleSelectorService(
        IWebHostEnvironment environment,
        SqlValidator validator)
    {
        _environment = environment;
        _validator = validator;
    }

    public sealed class Example
    {
        public string Id { get; set; } = "";
        public string Domain { get; set; } = "";
        public string Question { get; set; } = "";
        public string Sql { get; set; } = "";
        public Dictionary<string, JsonElement> Parameters { get; set; } = new();
        public List<string> Signals { get; set; } = new();
        public bool Temporal { get; set; }
    }

    public sealed record Match(Example Example, int Score);

    // El catálogo es un archivo interno mantenido por el desarrollador.
    // Rechazamos configuraciones inválidas en lugar de incorporarlas al prompt.
    public async Task<IReadOnlyList<Example>> GetValidatedExamplesAsync(
        string domain,
        CancellationToken cancellationToken = default)
    {
        var definition = KnowledgeRegistry.Get(domain);

        string path = Path.Combine(
            _environment.ContentRootPath,
            "Knowledge", "sql-examples.json");

        if (new FileInfo(path).Length > MaxCatalogBytes)
            throw new InvalidOperationException("Catálogo de ejemplos demasiado grande.");

        string json = await File.ReadAllTextAsync(path, cancellationToken);

        var catalog = JsonSerializer.Deserialize<List<Example>>(json, JsonOptions)
            ?? throw new InvalidOperationException("Catálogo de ejemplos inválido.");

        if (catalog.Count == 0 || catalog.Count > MaxCatalogEntries)
            throw new InvalidOperationException("Cantidad de ejemplos inválida.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<Example>();

        foreach (var example in catalog)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (example is null ||
                string.IsNullOrWhiteSpace(example.Id) ||
                !ids.Add(example.Id) ||
                !KnowledgeRegistry.IsRegistered(example.Domain))
            {
                throw new InvalidOperationException("Identificador o dominio de ejemplo inválido.");
            }

            if (!string.Equals(example.Domain, definition.Id,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrWhiteSpace(example.Question) ||
                example.Question.Length > 500 ||
                example.Parameters is null ||
                example.Signals is null ||
                example.Signals.Count == 0 ||
                example.Signals.Count > 20 ||
                example.Signals.Any(s => string.IsNullOrWhiteSpace(s) ||
                                         s.Length > 100 ||
                                         Normalize(s).Length == 0))
            {
                throw new InvalidOperationException($"Ejemplo incompleto: {example.Id}.");
            }

            bool hasFrom = example.Parameters.Keys.Any(
                k => k.Equals("@desde", StringComparison.OrdinalIgnoreCase));
            bool hasTo = example.Parameters.Keys.Any(
                k => k.Equals("@hasta", StringComparison.OrdinalIgnoreCase));

            if (hasFrom != example.Temporal || hasTo != example.Temporal)
                throw new InvalidOperationException($"Clasificación temporal inválida: {example.Id}.");

            var validation = _validator.Validate(
                definition.Id, example.Sql, example.Parameters);

            if (!validation.IsValid)
                throw new InvalidOperationException(
                    $"Ejemplo {example.Id} rechazado: {validation.Message}");

            validated.Add(example);
        }

        return validated.AsReadOnly();
    }

    // hasResolvedPeriod debe proceder de TemporalRequestPolicy, no del LLM.
    public async Task<IReadOnlyList<Match>> SelectAsync(
        string domain,
        string question,
        bool hasResolvedPeriod,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 1000)
            throw new ArgumentException("Pregunta inválida.", nameof(question));

        var examples = await GetValidatedExamplesAsync(domain, cancellationToken);
        string normalizedQuestion = Normalize(question);

        var candidates = examples
            .Where(e => e.Temporal == hasResolvedPeriod)
            .Select(e => new Match(e, Score(normalizedQuestion, e.Signals)))
            .Where(m => m.Score > 0)
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Example.Id, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
            return Array.Empty<Match>();

        // Evitar enviar ejemplos claramente menos relevantes.
        int best = candidates[0].Score;
        return candidates
            .Where(m => m.Score * 10 >= best * 7)
            .Take(MaxExamples)
            .ToList()
            .AsReadOnly();
    }

    private static int Score(string normalizedQuestion, IEnumerable<string> signals)
    {
        string padded = " " + normalizedQuestion + " ";
        return signals.Select(Normalize)
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Where(s => padded.Contains(" " + s + " ", StringComparison.Ordinal))
            .Sum(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    private static string Normalize(string text)
    {
        string decomposed = text.ToLowerInvariant()
            .Normalize(NormalizationForm.FormD);

        var builder = new StringBuilder();

        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        }

        return Regex.Replace(
            builder.ToString().Normalize(NormalizationForm.FormC),
            @"[^\p{L}\p{Nd}]+", " ").Trim();
    }
}
