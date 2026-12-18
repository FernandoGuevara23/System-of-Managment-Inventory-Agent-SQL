using Microsoft.Extensions.Caching.Memory;

namespace TRG2._0_VNET.Services.Agente;

public class ContextService
{
    private readonly SchemaService _schemaService;
    private readonly SemanticService _semanticService;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ContextService> _logger;

    private static readonly TimeSpan CacheDuration =
        TimeSpan.FromMinutes(15);

    public ContextService(
        SchemaService schemaService,
        SemanticService semanticService,
        IMemoryCache cache,
        ILogger<ContextService> logger)
    {
        _schemaService = schemaService;
        _semanticService = semanticService;
        _cache = cache;
        _logger = logger;
    }

    // Compatibilidad con los endpoints anteriores.

    public Task<object> BuildContextAsync(
        CancellationToken cancellationToken = default)
    {
        return BuildContextAsync(
            "inventario",
            cancellationToken
        );
    }

    // Construcción dinámica con caché.

    public async Task<object> BuildContextAsync(
        string domain,
        CancellationToken cancellationToken = default)
    {
        // 1. Validar el dominio.

        var definition = KnowledgeRegistry.Get(domain);

        // 2. Construir una clave independiente.

        string cacheKey =
            $"agent:knowledge:v1:{definition.Id}";

        // 3. Buscar el contexto en memoria.

        if (_cache.TryGetValue(
            cacheKey,
            out object? cachedContext)
            && cachedContext is not null)
        {
            _logger.LogInformation(
                "CACHE HIT: {Domain}",
                definition.Id
            );

            return cachedContext;
        }

        _logger.LogInformation(
            "CACHE MISS: {Domain}",
            definition.Id
        );

        // 4. Recuperar metadatos SQL.

        var schema = await _schemaService
            .GetSchemaAsync(
                definition.Id,
                cancellationToken
            );

        // 5. Recuperar conocimiento semántico.

        var knowledge = await _semanticService
            .GetKnowledgeAsync(
                definition.Id,
                cancellationToken
            );

        // 6. Construir el contexto.

        var context = new
        {
            Domain = definition.Id,
            Schema = schema,
            Knowledge = knowledge
        };

        // 7. Almacenar temporalmente.

        _cache.Set(
            cacheKey,
            context,
            CacheDuration
        );

        // 8. Devolver el contexto.

        return context;
    }

    // Eliminar el contexto almacenado de un dominio.

    public void Invalidate(string domain)
    {
        var definition = KnowledgeRegistry.Get(domain);

        string cacheKey =
            $"agent:knowledge:v1:{definition.Id}";

        _cache.Remove(cacheKey);

        _logger.LogInformation(
            "Contexto invalidado: {Domain}",
            definition.Id
        );
    }
}