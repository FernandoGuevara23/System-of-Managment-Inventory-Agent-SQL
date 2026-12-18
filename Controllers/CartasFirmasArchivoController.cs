using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.Services;
namespace TRG2._0_VNET.Controllers;
[ApiController]
[Route("api/cartas/firmas-archivo")]





























public sealed class CartasFirmasArchivoController(SignatureFolderMonitor monitor, CartasService cards, ILogger<CartasFirmasArchivoController> logger) : ControllerBase
{
    [HttpGet("carpeta")]
    public IActionResult Folder()
    {
        try { return Ok(new { success = true, data = monitor.Inbox() }); }
        catch (CartaException e) { return StatusCode(e.Status, new { success = false, error = e.Message }); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        { logger.LogError(e, "No se pudo consultar la carpeta de firmas"); return Conflict(new { success = false, error = "Revisa la ruta de firmas configurada en el servidor." }); }
    }
    [HttpGet("opciones-carga-directa")]
    public IActionResult DirectUploadOptions() => Ok(new
    {
        success = true,
        data = new { enabled = true, maxFileBytes = monitor.MaxUploadBytes }
    });
    [HttpGet("destinos")]
    public IActionResult Destinations([FromQuery] string? folder)
    {
        try { return Ok(new { success = true, data = monitor.Destinations(folder) }); }
        catch (CartaException e) { return StatusCode(e.Status, new { success = false, error = e.Message }); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        { logger.LogError(e, "No se pudieron consultar las carpetas destino de firmas"); return Conflict(new { success = false, error = "No se pudieron consultar las carpetas disponibles. Revisa la ruta y los permisos de IIS." }); }
    }
    [HttpPost("probar-conexion")]
    public IActionResult CheckFolderConnection()
    {
        try { return Ok(new { success = true, data = monitor.CheckFolderConnection() }); }
        catch (CartaException e) { return StatusCode(e.Status, new { success = false, error = e.Message }); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(e, "No se pudo comprobar la carpeta de firmas");
            return Conflict(new { success = false, error = "No se pudo comprobar la carpeta. Revisa la ruta configurada en el servidor." });
        }
    }
    [HttpPost("{id:int}/subir")]
    [RequestSizeLimit(260 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 260 * 1024 * 1024)]
    public async Task<IActionResult> UploadForCard(int id, [FromForm] IFormFile? archivo, [FromForm] string? payroll,
        CancellationToken token)
    {
        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)) return Unauthorized(new { success = false, error = "Inicia sesión para subir el PDF firmado." });
        if (archivo == null) return BadRequest(new { success = false, error = "Selecciona un archivo PDF." });
        try
        {
            if (archivo.Length < 10 || archivo.Length > monitor.MaxUploadBytes)
                throw new CartaException($"El PDF debe contener información y no superar {monitor.MaxUploadBytes / 1024 / 1024} MB.", 413);
            await using var stream = archivo.OpenReadStream();
            var card = await cards.AttachSignedPdf(id, payroll, archivo.FileName, "", stream, actor, token);
            return Ok(new { success = true, data = new { nombre = archivo.FileName, carta = await cards.DtoWithEmails(card) } });
        }
        catch (CartaException e) { return StatusCode(e.Status, new { success = false, error = e.Message }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            logger.LogError(e, "No se pudo asociar el PDF firmado a la carta {CartaId}", id);
            return Conflict(new { success = false, error = "No se pudo guardar el PDF firmado. Revisa el almacenamiento configurado en el servidor." });
        }
    }
    [HttpPost("subir")]
    [RequestSizeLimit(260 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 260 * 1024 * 1024)]
    public async Task<IActionResult> Upload([FromForm] IFormFile? archivo, [FromForm] bool confirmar, CancellationToken token)
    {
        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)) return Unauthorized(new { success = false, error = "Inicia sesión para subir el PDF firmado." });
        if (archivo == null || !confirmar) return BadRequest(new { success = false, error = "Selecciona un PDF y confirma que revisaste su firma." });
        try
        {
            var name = await monitor.Upload(archivo, actor, token);
            // Upload confirmation applies only to this file, never to the other PDFs in the folder.
            var revision = await monitor.Scan(actor, token, includeExisting: true, onlyFilename: name);
            return Ok(new { success = true, data = new { nombre = name, revision } });
        }
        catch (CartaException e) { return StatusCode(e.Status, new { success = false, error = e.Message }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException)
        {
            logger.LogError(e, "No se pudo subir un PDF firmado por {Actor}", actor);
            return Conflict(new { success = false, error = "No se pudo guardar el PDF. Revisa que esté completo y que IIS tenga permiso de escritura en la carpeta." });
        }
    }
    [HttpGet("estado")]
    public IActionResult Status() => Ok(new { success = true, data = monitor.Status });
    public sealed class VerificationRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("incluir_existentes")]
        public bool IncludeExisting { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("confirmar_existentes")]
        public bool ConfirmExisting { get; set; }
    }
    [HttpPost("verificar")]
    public async Task<IActionResult> Scan([FromBody] VerificationRequest request, CancellationToken token)
    {
        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (request.IncludeExisting && (!request.ConfirmExisting || string.IsNullOrWhiteSpace(actor)))
            return BadRequest(new { success = false, error = "Se requiere confirmación explícita del administrador para incluir archivos anteriores." });
        return Ok(new { success = true, data = await monitor.Scan(actor, token, request.IncludeExisting && request.ConfirmExisting, forceReview: request.IncludeExisting && request.ConfirmExisting) });
    }
}
