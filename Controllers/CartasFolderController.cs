using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Route("api/cartas")]
public sealed class CartasFolderController(CartaFolderBrowser browser, CartasService cards, ILogger<CartasFolderController> logger) : ControllerBase
{
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (CartaException ex) { return StatusCode(ex.Status, new { success = false, error = ex.Message }); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "No se pudo consultar o vincular el PDF de la carpeta");
            return StatusCode(500, new { success = false, error = "No se pudo completar la operación. Revisa el registro del servidor." });
        }
    }

    [HttpGet("archivos-carpeta")]
    public Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1, [FromQuery] bool refresh = false) => Run(() =>
    {
        Response.Headers.CacheControl = "no-store";
        return Task.FromResult<IActionResult>(Ok(new { success = true, data = browser.List(q, page, refresh) }));
    });

    [HttpGet("archivos-carpeta/{fileId}/pdf")]
    public Task<IActionResult> Preview(string fileId, CancellationToken token) => Run(async () =>
    {
        var selection = browser.Select(fileId);
        var stream = await browser.Open(selection, token);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(selection.Name);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, "application/pdf", enableRangeProcessing: true);
    });

    public sealed record LinkRequest(string? ArchivoId, int Ciclo = 1, string? VinculoAnterior = null);

    [HttpGet("{id:int}/pdf-vinculado")]
    public Task<IActionResult> OriginalLinkedDocument(int id, CancellationToken token) => Run(async () =>
    {
        var selection = await cards.LinkedPdf(id, null, null, token, originalDocument: true)
            ?? throw new CartaException("La carta original no tiene un PDF vinculado por referencia.", 404);
        var stream = await browser.Open(selection, token);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(selection.Name);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, "application/pdf", enableRangeProcessing: true);
    });

    [HttpPost("{id:int}/pdf-vinculado")]
    public Task<IActionResult> Link(int id, [FromBody] LinkRequest request, CancellationToken token) => LinkCore(id, null, request, token);

    [HttpPost("{id:int}/participantes/{payroll:int}/pdf-vinculado")]
    public Task<IActionResult> LinkPerson(int id, int payroll, [FromBody] LinkRequest request, CancellationToken token) => LinkCore(id, payroll.ToString(), request, token);

    private Task<IActionResult> LinkCore(int id, string? payroll, LinkRequest request, CancellationToken token) => Run(async () =>
    {
        var actor = User.FindFirstValue(ClaimTypes.Name);
        if (string.IsNullOrWhiteSpace(actor)) return Unauthorized(new { success = false, error = "Inicia sesión para vincular el documento." });
        if (string.IsNullOrWhiteSpace(request.ArchivoId)) throw new CartaException("Selecciona un PDF para vincular.");
        var selection = browser.Select(request.ArchivoId);

        await using var stream = await browser.Open(selection, token);
        var card = await cards.LinkFolderPdf(id, payroll, request.Ciclo, request.VinculoAnterior ?? "", selection, actor, token);
        return Ok(new { success = true, data = await cards.DtoWithEmails(card), message = "PDF vinculado y firma registrada." });
    });
}
