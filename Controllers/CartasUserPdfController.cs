using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Route("api/cartas/{id:int}/pdf-usuario")]
public sealed class CartasUserPdfController(CartasService cards, ILogger<CartasUserPdfController> logger) : ControllerBase
{
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        if (string.IsNullOrWhiteSpace(User.FindFirstValue(ClaimTypes.Name))) return Unauthorized(new { success = false, error = "Inicia sesión para consultar la carta." });
        Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (CartaException e) { return StatusCode(e.Status, new { success = false, error = e.Message }); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "No se pudo registrar o consultar la referencia manual de la carta");
            return StatusCode(500, new { success = false, error = "Movimiento no realizado. Revisa el registro del servidor." });
        }
    }

    [HttpGet]
    public Task<IActionResult> Get(int id, [FromQuery] string? payroll, [FromQuery] int? ciclo, CancellationToken token) =>
        Run(async () => Ok(new { success = true, data = await cards.UserPdfInfo(id, payroll, ciclo, token) }));

    [HttpPost]
    [RequestSizeLimit(260 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 260 * 1024 * 1024)]
    public Task<IActionResult> Confirm(int id, [FromForm] ConfirmUserPdfRequest request, [FromForm] IFormFile? archivo, CancellationToken token) =>
        Run(async () =>
        {
            if (archivo == null) throw new CartaException("Selecciona el PDF firmado que revisaste.");
            if (archivo.Length != request.Tamano) throw new CartaException("El tamaño del archivo no coincide con el documento revisado.", 409);
            await using var content = archivo.OpenReadStream();
            return Ok(new { success = true, data = await cards.DtoWithEmails(
                await cards.ConfirmUserPdf(id, request, User.FindFirstValue(ClaimTypes.Name)!, content, token)) });
        });
}
