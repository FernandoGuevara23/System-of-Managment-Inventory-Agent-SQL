namespace TRG2._0_VNET.Services.Agente;

public class ContextService
{
    private readonly SchemaService _schemaService;
    private readonly SemanticService _semanticService;

    public ContextService(
        SchemaService schemaService,
        SemanticService semanticService)
    {
        _schemaService = schemaService;
        _semanticService = semanticService;
    }

    // Compatibilidad con el generador actual.
    public async Task<object> BuildContextAsync(
        CancellationToken cancellationToken = default)
    {
        var schema = await _schemaService.GetSchemaAsync(
            cancellationToken
        );

        var knowledge = await _semanticService
            .GetKnowledgeAsync(cancellationToken);

        return new
        {
            Schema = schema,
            Knowledge = knowledge
        };
    }

    // Construcción de contexto dinámico.
    public async Task<object> BuildContextAsync(
        string domain,
        CancellationToken cancellationToken = default)
    {
        var definition = KnowledgeRegistry.Get(domain);

        // 1. Recuperar el esquema seleccionado.
        var schema = await _schemaService.GetSchemaAsync(
            definition.Id,
            cancellationToken
        );

        // 2. Recuperar el conocimiento seleccionado.
        var knowledge = await _semanticService
            .GetKnowledgeAsync(
                definition.Id,
                cancellationToken
            );

        // 3. Combinar ambos componentes.
        return new
        {
            Domain = definition.Id,

            Schema = schema,

            Knowledge = knowledge
        };
    }
}