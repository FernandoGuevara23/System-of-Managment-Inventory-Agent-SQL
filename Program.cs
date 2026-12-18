using Microsoft.Extensions.FileProviders;
using TRG2._0_VNET;
using TRG2._0_VNET.Services.Agente;

var builder = WebApplication.CreateBuilder(args);


Console.WriteLine(
   $"AI BaseUrl: {builder.Configuration["AI:BaseUrl"]}");

Console.WriteLine(
   $"AI Model: {builder.Configuration["AI:Model"]}");

Console.WriteLine(
   $"API Key configurada: " +
   !string.IsNullOrWhiteSpace(
       builder.Configuration["AI:ApiKey"]));

builder.Services.AddHttpClient<LlmService>(
   (services, client) =>
   {
       var configuration =
           services.GetRequiredService<IConfiguration>();

       var baseUrl = configuration["AI:BaseUrl"]
           ?? throw new InvalidOperationException(
               "AI:BaseUrl no configurada.");

       client.BaseAddress = new Uri(baseUrl);

       client.Timeout = TimeSpan.FromSeconds(60);
   }
);

builder.Services.AddScoped<SqlGeneratorService>();
builder.Services.AddScoped<SchemaService>();
builder.Services.AddScoped<SemanticService>();
builder.Services.AddScoped<ContextService>();
builder.Services.AddScoped<SqlValidator>();
builder.Services.AddScoped<SqlExecutor>();
builder.Services.AddScoped<ResponseService>();
builder.Services.AddScoped<AgentService>();
builder.Services.AddSingleton<ConversationMemoryService>();
builder.Services.AddScoped<KnowledgeSelectorService>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<SqlExampleSelectorService>();
builder.Services.AddAgentLocalLookup(
    builder.Configuration
);
ApplicationSetup.AddApplication(builder);

var app = builder.Build();

// --- CONFIGURACIÓN PARA SERVIR CARTAS RESPONSIVAS ---
var rutaCarpeta = @"C:\Users\Invitado\Desktop\CartasResponsivas";

if (!Directory.Exists(rutaCarpeta))
{
    Directory.CreateDirectory(rutaCarpeta);
}

app.UseFileServer(new FileServerOptions
{
    FileProvider = new PhysicalFileProvider(rutaCarpeta),
    RequestPath = "/cartas",
    EnableDirectoryBrowsing = true
});


ApplicationSetup.UseApplication(app);

app.Run();