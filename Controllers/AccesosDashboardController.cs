using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace TRG2._0_VNET.Controllers;

[ApiController, Authorize, Route("api/dashboard/accesos")]
public sealed class AccesosDashboardController(IWebHostEnvironment environment, ILogger<AccesosDashboardController> logger) : ControllerBase
{
    public sealed record Preferences(string[] Accesos, string Version);
    private static readonly HashSet<string> Allowed = ["crear-empleado", "editar-empleado", "crear-equipo", "editar-equipo", "reasignar-equipo", "stock-equipo", "crear-linea", "editar-linea", "cambio-linea", "cartas", "cartas-enviar", "cartas-firmar", "empleados", "equipos", "lineas", "scrap", "donaciones", "produccion", "ventas", "historial", "reporte-scrap", "reporte-donaciones", "reporte-produccion", "reporte-ventas", "catalogos", "modelos"];
    private static readonly string[] Defaults = ["crear-empleado", "crear-equipo", "crear-linea", "cartas"];
    [HttpGet]
    public Task<IActionResult> Get(CancellationToken token) => Access(null, token);
    [HttpPut]
    public Task<IActionResult> Put([FromBody] Preferences preferences, CancellationToken token) => Access(preferences, token);
    private async Task<IActionResult> Access(Preferences? requested, CancellationToken token)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || id <= 0) return Unauthorized();
        if (requested != null && (requested.Accesos == null || requested.Accesos.Length > Allowed.Count
            || requested.Accesos.Distinct().Count() != requested.Accesos.Length || requested.Accesos.Any(key => key == null || !Allowed.Contains(key))))
            return BadRequest(new { success = false, error = "La selección contiene accesos inválidos o duplicados." });
        try
        {
            var folder = Path.Combine(environment.ContentRootPath, "App_Data", "PreferenciasDashboard");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, id + ".json");
            await using var gate = await Lock(path + ".lock", token);
            var current = System.IO.File.Exists(path)
                ? JsonSerializer.Deserialize<Preferences>(await System.IO.File.ReadAllTextAsync(path, token)) ?? throw new JsonException("Configuración vacía")
                : new Preferences(Defaults, "");
            if (current.Accesos == null) throw new JsonException("Configuración no válida");
            if (requested != null)
            {
                if (requested.Version != current.Version) return Conflict(new { success = false, error = "La configuración cambió en otra ventana. Recarga tus accesos antes de guardar." });
                current = new Preferences(requested.Accesos, Guid.NewGuid().ToString("N"));
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { await System.IO.File.WriteAllTextAsync(temp, JsonSerializer.Serialize(current), token); System.IO.File.Move(temp, path, true); }
                finally { if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp); }
            }
            return Ok(new { success = true, data = new { accesos = current.Accesos.Where(Allowed.Contains).ToArray(), version = current.Version } });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogError(error, "No se pudieron gestionar los accesos del administrador {Id}", id);
            return StatusCode(503, new { success = false, error = "No se pudo leer o guardar tu configuración de accesos. Revisa los permisos de App_Data en el servidor." });
        }
    }
    private static async Task<FileStream> Lock(string path, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 20) { await Task.Delay(100, token); }
        }
    }
}
