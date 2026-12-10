using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TRG2._0_VNET.Services.Agente
{
    public class LlmService
    {
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;

        public LlmService(
            HttpClient httpClient,
            IConfiguration configuration)
        {
            _httpClient = httpClient;
            _configuration = configuration;
        }

        public async Task<string> GenerateAsync(
            string systemPrompt,
            string userMessage,
            CancellationToken cancellationToken = default)
        {
            var apiKey = _configuration["AI:ApiKey"];

            var model = _configuration["AI:Model"]
                ?? throw new InvalidOperationException(
                    "Modelo de IA no configurado.");

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new InvalidOperationException(
                    "API Key no configurada.");
            }

            var requestBody = new
            {
                model = model,

                temperature = _configuration
                    .GetValue<double>("AI:Temperature", 0),

                max_completion_tokens = 4096,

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

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "chat/completions"
            );

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer", apiKey);

            request.Content = JsonContent.Create(requestBody);

            using var response = await _httpClient.SendAsync(
                request,
                cancellationToken
            );
            Console.WriteLine(
            $"Groq HTTP: {(int)response.StatusCode}");

            foreach (var header in response.Headers)
            {
                if (header.Key.StartsWith(
                        "x-ratelimit",
                        StringComparison.OrdinalIgnoreCase)
                    || header.Key.Equals(
                        "retry-after",
                        StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(
                        $"{header.Key}: " +
                        $"{string.Join(", ", header.Value)}");
                }
            }
            response.EnsureSuccessStatusCode();

            string responseBody = await response.Content
                .ReadAsStringAsync(cancellationToken);

            using var document =
                JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty( "usage", out var usage))
            {
                Console.WriteLine(
                    $"Consumo IA: {usage.GetRawText()}");
            }

            var choice = document.RootElement
                .GetProperty("choices")[0];

            if (choice.GetProperty("finish_reason")
                    .GetString() != "stop")
            {
                throw new InvalidOperationException(
                    "La respuesta del modelo está incompleta.");
            }

            var content = choice
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            return content
                ?? throw new InvalidOperationException(
                    "El modelo no devolvió contenido.");
        }
        }
    }
