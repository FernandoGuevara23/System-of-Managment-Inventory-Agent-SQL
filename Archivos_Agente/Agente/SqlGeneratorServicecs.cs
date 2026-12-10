using System.Text.Json;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class SqlGeneratorService
{
    private readonly ContextService _contextService;
    private readonly LlmService _llmService;
    private readonly IWebHostEnvironment _environment;

    public SqlGeneratorService(
        ContextService contextService,
        LlmService llmService,
        IWebHostEnvironment environment)
    {
        _contextService = contextService;
        _llmService = llmService;
        _environment = environment;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };


    public Task<SqlGenerationDto> GenerateAsync(
        string question,
        CancellationToken cancellationToken = default)
    {
        return GenerateAsync(
            question,
            null,
            cancellationToken
        );
    }

 
    public async Task<SqlGenerationDto> GenerateAsync(
        string question,
        ConversationContextDto? conversation,
        CancellationToken cancellationToken = default)
    {
        // 1. Validar la pregunta.

        if (string.IsNullOrWhiteSpace(question))
        {
            throw new ArgumentException(
                "La pregunta no puede estar vacía.",
                nameof(question)
            );
        }

        question = question.Trim();

        // 2. Obtener el conocimiento estructural
        // y semántico de la base de datos.

        var context = await _contextService
            .BuildContextAsync(cancellationToken);

        string contextJson =
            JsonSerializer.Serialize(context);

        // 3. Obtener la ruta del prompt.

        string promptPath = Path.Combine(
            _environment.ContentRootPath,
            "Prompts",
            "sql-generation.txt"
        );

        if (!File.Exists(promptPath))
        {
            throw new FileNotFoundException(
                "No se encontró el prompt de generación SQL.",
                promptPath
            );
        }

        // 4. Leer las instrucciones del agente.

        string basePrompt = await File.ReadAllTextAsync(
            promptPath,
            cancellationToken
        );

        // 5. Construir el prompt del sistema.

        string systemPrompt =
            $"{basePrompt}\n\n" +
            $"CONTEXTO AUTORIZADO DE LA BASE DE DATOS:\n" +
            $"{contextJson}";

        // 6. Construir el mensaje del usuario.
        // Si existe una conversación anterior,
        // se incorpora el contexto estructurado.

        string userMessage;

        if (conversation is null)
        {
            userMessage = question;
        }
        else
        {
            userMessage = JsonSerializer.Serialize(new
            {
                previousContext = new
                {
                    lastQuestion = conversation.LastQuestion,
                    lastSql = conversation.LastSql,
                    parameters = conversation.Parameters
                },

                currentQuestion = question
            });
        }

        // 7. Enviar la solicitud al modelo de IA.
        // Se realiza una sola llamada a Groq.

        string response = await _llmService.GenerateAsync(
            systemPrompt,
            userMessage,
            cancellationToken
        );

        // 8. Deserializar la respuesta del modelo.

        SqlGenerationDto? result;

        try
        {
            result = JsonSerializer.Deserialize<SqlGenerationDto>(
                response,
                JsonOptions
            );
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                "El modelo devolvió un JSON inválido.",
                ex
            );
        }

        // 9. Validar la estructura de la respuesta.

        if (result is null)
        {
            throw new InvalidOperationException(
                "El modelo no devolvió una respuesta válida."
            );
        }

        if (result.Parameters is null ||
            string.IsNullOrWhiteSpace(result.Intent) ||
            string.IsNullOrWhiteSpace(result.Explanation))
        {
            throw new InvalidOperationException(
                "La respuesta del modelo está incompleta."
            );
        }

        // 10. Validar el estado de la respuesta.

        switch (result.Status)
        {
            case "query":

                if (string.IsNullOrWhiteSpace(result.Sql))
                {
                    throw new InvalidOperationException(
                        "La consulta SQL generada está vacía."
                    );
                }

                break;

            case "unsupported":
            case "clarification":

                if (result.Sql is not null ||
                    result.Parameters.Count != 0)
                {
                    throw new InvalidOperationException(
                        "Respuesta de abstención inválida."
                    );
                }

                break;

            default:

                throw new InvalidOperationException(
                    "El modelo devolvió un estado desconocido."
                );
        }

        // 11. Devolver la propuesta SQL.
        // La seguridad de la consulta será comprobada
        // posteriormente mediante SqlValidator.

        return result;
    }
}