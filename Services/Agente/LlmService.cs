using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TRG2._0_VNET.Services.Agente;

public class LlmService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LlmService> _logger;

    public LlmService(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<LlmService> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<string> GenerateAsync(
        string systemPrompt,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        // 1. Recuperar configuración.

        string apiKey = _configuration["AI:ApiKey"]
            ?? throw new InvalidOperationException(
                "AI:ApiKey no configurada.");

        string model = _configuration["AI:Model"]
            ?? "openai/gpt-oss-20b";

        double temperature = _configuration
            .GetValue<double>("AI:Temperature", 0);

        string reasoningEffort =
            _configuration["AI:ReasoningEffort"]
            ?? "medium";

        // 2. Validar nivel de razonamiento.

        if (reasoningEffort is not ("low" or "medium" or "high"))
        {
            throw new InvalidOperationException(
                "AI:ReasoningEffort debe ser low, medium o high.");
        }

        // 3. Validar entradas.

        if (string.IsNullOrWhiteSpace(systemPrompt) ||
            string.IsNullOrWhiteSpace(userMessage))
        {
            throw new ArgumentException(
                "Las instrucciones y la pregunta son obligatorias.");
        }

        // 4. Construir cuerpo de la solicitud.

        var body = new
        {
            model = model,

            temperature = temperature,

            reasoning_effort = reasoningEffort,

            max_completion_tokens = 4096,

            stream = false,

            response_format = new
            {
                type = "json_object"
            },

            messages = new[]
            {
                new
                {
                    role = "system",
                    content = systemPrompt
                },
                new
                {
                    role = "user",
                    content = userMessage
                }
            }
        };

        // 5. Preparar solicitud HTTP.

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "chat/completions"
        );

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer",
                apiKey
            );

        request.Content = JsonContent.Create(body);

        // 6. Registrar configuración de la solicitud.

        _logger.LogInformation(
            "Groq: Modelo={Model}, ReasoningEffort={Effort}",
            model,
            reasoningEffort
        );

        // 7. Enviar solicitud a Groq.

        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken
        );

        // 8. Registrar estado HTTP.

        _logger.LogInformation(
            "Groq HTTP: {StatusCode}",
            (int)response.StatusCode
        );

        // 9. Registrar límites de consumo.

        LogRateLimits(response);

        // 10. Leer respuesta.

        string responseBody =
            await response.Content.ReadAsStringAsync(
                cancellationToken
            );

        // 11. Comprobar errores HTTP.

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Groq devolvió un error HTTP {StatusCode}",
                (int)response.StatusCode
            );

            throw new HttpRequestException(
                $"Error de Groq: HTTP {(int)response.StatusCode}",
                null,
                response.StatusCode
            );
        }

        // 12. Interpretar respuesta JSON.

        using var document =
            JsonDocument.Parse(responseBody);

        var root = document.RootElement;

        // 13. Registrar consumo de tokens.

        if (root.TryGetProperty(
            "usage",
            out var usage))
        {
            _logger.LogInformation(
                "Consumo IA: {Usage}",
                usage.GetRawText()
            );
        }

        // 14. Comprobar que existen resultados.

        if (!root.TryGetProperty(
                "choices",
                out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            throw new InvalidOperationException(
                "Groq no devolvió resultados."
            );
        }

        var choice = choices[0];

        // 15. Comprobar que la generación terminó.

        if (!choice.TryGetProperty(
                "finish_reason",
                out var finishReason) ||
            finishReason.GetString() != "stop")
        {
            throw new InvalidOperationException(
                "La generación no terminó correctamente."
            );
        }

        // 16. Recuperar el mensaje generado.

        if (!choice.TryGetProperty(
                "message",
                out var message) ||
            !message.TryGetProperty(
                "content",
                out var content) ||
            content.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                "Groq no devolvió contenido válido."
            );
        }

        string? result = content.GetString();

        if (string.IsNullOrWhiteSpace(result))
        {
            throw new InvalidOperationException(
                "La respuesta de Groq está vacía."
            );
        }

        // 17. Devolver contenido al SqlGeneratorService.

        return result;
    }

   

    private void LogRateLimits(
        HttpResponseMessage response)
    {
        string[] headers =
        {
            "x-ratelimit-limit-requests",
            "x-ratelimit-limit-tokens",
            "x-ratelimit-remaining-requests",
            "x-ratelimit-remaining-tokens",
            "x-ratelimit-reset-requests",
            "x-ratelimit-reset-tokens",
            "retry-after"
        };

        foreach (string header in headers)
        {
            if (response.Headers.TryGetValues(
                header,
                out var values))
            {
                _logger.LogInformation(
                    "{Header}: {Value}",
                    header,
                    string.Join(", ", values)
                );
            }
        }
    }
}