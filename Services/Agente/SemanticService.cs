using System.Text.Json;

namespace TRG2._0_VNET.Services.Agente;

public class SemanticService
{
    private readonly IWebHostEnvironment _environment;

    public SemanticService(
        IWebHostEnvironment environment)
    {
        _environment = environment;
    }

    // Compatibilidad con el funcionamiento anterior.
    public Task<JsonElement> GetKnowledgeAsync(
        CancellationToken cancellationToken = default)
    {
        return GetKnowledgeAsync(
            "inventario",
            cancellationToken
        );
    }

    // Recuperación dinámica del conocimiento.
    public async Task<JsonElement> GetKnowledgeAsync(
        string domain,
        CancellationToken cancellationToken = default)
    {
        // 1. Obtener el dominio autorizado.
        var definition = KnowledgeRegistry.Get(domain);

        // 2. Construir ruta del archivo.
        string path = Path.Combine(
            _environment.ContentRootPath,
            "Knowledge",
            definition.KnowledgeFile
        );

        // 3. Comprobar que existe.
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "No se encontró el archivo de conocimiento.",
                path
            );
        }

        // 4. Leer el JSON.
        string json = await File.ReadAllTextAsync(
            path,
            cancellationToken
        );

        // 5. Interpretar el documento.
        using var document = JsonDocument.Parse(json);

        if (document.RootElement.ValueKind
            != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                "El conocimiento debe ser un objeto JSON."
            );
        }

        // 6. Devolver una copia independiente.
        return document.RootElement.Clone();
    }
}