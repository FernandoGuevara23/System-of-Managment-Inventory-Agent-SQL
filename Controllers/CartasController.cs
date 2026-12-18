using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Data;
using TRG2._0_VNET.Services;
namespace TRG2._0_VNET.Controllers;

[ApiController]
[Route("api/cartas")]
public sealed class CartasController(InventarioDbContext db, CartasService cards, ICartaPdf pdf, ILogger<CartasController> logger, CartaFolderBrowser folderBrowser) : ControllerBase
{
    private string? Actor => User.FindFirstValue(ClaimTypes.Name);
    private async Task<string?> FullActor() => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? (await db.Administradors.FindAsync(id))?.Nombre_Completo?.Trim() is { Length: > 0 } full ? full : Actor : Actor;
    private async Task<JsonObject> Payload()
    {
        try { return await JsonNode.ParseAsync(Request.Body) as JsonObject ?? new(); }
        catch (JsonException) { return new(); }
    }
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action, string error)
    {
        try { return await action(); }
        catch (CartaException e)
        {
            if (e.Status >= 500) logger.LogWarning("Cartas: {Error}", e.Message);
            return e.Code == null ? StatusCode(e.Status, new { success = false, error = e.Message }) : StatusCode(e.Status, new { success = false, error = e.Message, code = e.Code });
        }
        catch (Exception e) when (e is not OperationCanceledException)
        { logger.LogError(e, "Error en cartas responsivas"); return StatusCode(500, new { success = false, error }); }
    }
    private IActionResult SignedPdfFile((byte[] Bytes, string Filename) document)
    {
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(document.Filename);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.CacheControl = "no-store";
        return File(document.Bytes, "application/pdf");
    }

    private async Task<bool> HasRecoverableUserPdf(int id, string? payroll, int? cycle, CancellationToken token)
    {
        if ((await cards.UserPdfInfo(id, payroll, cycle, token)).Referencia == null) return false;
        return await cards.StoredSignedPdf(id, payroll, token) is not null
            || await cards.LinkedPdf(id, payroll, cycle, token) is not null;
    }

    private async Task<IActionResult?> LinkedPdfFile(int id, string? payroll = null, int? cycle = null)
    {
        if (await cards.LinkedPdf(id, payroll, cycle, HttpContext.RequestAborted) is not { } linked) return null;
        var stream = await folderBrowser.Open(linked, HttpContext.RequestAborted);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(linked.Name);
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, "application/pdf", enableRangeProcessing: true);
    }

    [HttpPost("generar")]
    public Task<IActionResult> Generate() => Run(async () => {
        var payload = await Payload(); if (payload.Count == 0) throw new CartaException("No se recibieron datos para generar la carta");
        var card = await cards.Create(payload, Actor, await FullActor());
        return StatusCode(201, new { success = true, message = "Carta generada correctamente. Revisa el PDF antes de enviarla.", data = await cards.DtoWithEmails(card) });
    }, "No se pudo guardar la carta por un error de base de datos.");
    [HttpPost("{id:int}/enviar")]
    public Task<IActionResult> Send(int id) => Run(async () => {
        var payload = await Payload(); var confirm = payload["confirmar_reenvio"] is JsonValue value && value.TryGetValue<bool>(out var yes) && yes;
        var card = await cards.Send(id, confirm, Actor); return Ok(new { success = true, message = "Carta enviada correctamente", data = await cards.DtoWithEmails(card) });
    }, "No se pudo enviar la carta por un error interno.");
    [HttpPost("{id:int}/cerrar")]
    public Task<IActionResult> Close(int id) => Run(async () =>
        Ok(new { success = true, message = "Carta cerrada correctamente", data = await cards.DtoWithEmails(await cards.Close(id, Actor, HttpContext.RequestAborted)) }),
        "No se pudo cerrar la carta por un error interno.");
    [HttpPost("enviar")]
    public Task<IActionResult> CompatibilitySend() => Run(async () => {
        var payload = await Payload(); if (payload.Count == 0) throw new CartaException("No se recibieron datos para enviar la carta");
        var tag = CartasService.Pick(payload, "service_tag", "Service_Tag");
        var active = await db.cartas_responsivas.Where(c => c.service_tag == tag && CartasService.Active.Contains(c.estado)).OrderByDescending(c => c.id).ToListAsync();
        if (active.Count > 1) throw new CartaException("El equipo tiene más de una carta activa. Corrige el historial antes de generar otra carta.", 409);
        var card = active.FirstOrDefault() ?? await cards.Create(payload, Actor, await FullActor());
        var confirm = payload["confirmar_reenvio"] is JsonValue value && value.TryGetValue<bool>(out var yes) && yes;
        card = await cards.Send(card.id, confirm, Actor);
        return Ok(new { success = true, message = "Carta enviada correctamente", data = await cards.DtoWithEmails(card) });
    }, "No se pudo enviar la carta por un error interno.");
    [HttpGet("{id:int}/pdf")]
    [HttpGet("{id:int}/pdf/{filename}")]
    public Task<IActionResult> Pdf(int id, [FromQuery] bool historico = false, [FromRoute] string? filename = null, [FromQuery] bool archivoAnterior = false) => Run(async () => {
        if (!historico && !archivoAnterior && (await cards.UserPdfInfo(id, null, null, HttpContext.RequestAborted)).Referencia != null
            && !await HasRecoverableUserPdf(id, null, null, HttpContext.RequestAborted))
            throw new CartaException("Este PDF permanece con el usuario. Selecciónalo desde el Explorador en Ver carta; no hay una copia nueva en el servidor.", 409, "PDF_USUARIO_REQUIERE_SELECCION");
        if (!historico && await LinkedPdfFile(id) is { } linked) return linked;
        if (!historico && await cards.StoredSignedPdf(id, null, HttpContext.RequestAborted) is { } signed) return SignedPdfFile(signed);
        var card = await cards.Find(id);
        var snapshot = CartasService.PdfVersion(card, await cards.Snapshot(card), historico); var bytes = await pdf.Render(snapshot);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline"); disposition.SetHttpFileName(Path.GetFileNameWithoutExtension(CartaPdf.Filename(snapshot)) + (historico ? "-historico.pdf" : "-vigente.pdf")); Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.CacheControl = "no-store";
        return File(bytes, "application/pdf");
    }, "No se pudo generar el PDF de la carta.");
    [HttpPatch("{id:int}/marcar-firmada")]
    public Task<IActionResult> Sign(int id) => Run(async () => Ok(new { success = true, data = await cards.DtoWithEmails(await cards.Sign(id)) }), "No se pudo guardar la firma de la carta.");

    [HttpGet("{id:int}/participantes")]
    public Task<IActionResult> Participants(int id) => Run(async () =>
        Ok(new { success = true, data = await cards.DtoWithEmails(await cards.Find(id)) }), "No se pudo consultar la entrega.");

    [HttpPost("{id:int}/participantes/{payroll:int}")]
    public Task<IActionResult> AddPerson(int id, int payroll) => Run(async () =>
        Ok(new { success = true, data = await cards.DtoWithEmails(await cards.AddParticipant(id, payroll, Actor)) }),
        "No se pudo agregar al empleado a la entrega compartida.");

    [HttpPost("{id:int}/enviar-pendientes")]
    public Task<IActionResult> Pending(int id) => Run(async () =>
        Ok(await cards.SendPending(id, Actor)), "No se pudo completar el envío de pendientes.");

    [HttpPost("{id:int}/participantes/{payroll:int}/enviar")]
    public Task<IActionResult> SendPerson(int id, int payroll) => Run(async () => {
        var payload = await Payload();
        var confirm = payload["confirmar_reenvio"] is JsonValue v && v.TryGetValue<bool>(out var yes) && yes;
        return Ok(new { success = true, data = await cards.DtoWithEmails(await cards.SendParticipant(id, payroll.ToString(), confirm, Actor)) });
    }, "No se pudo enviar la carta individual.");

    [HttpPost("{id:int}/participantes/{payroll:int}/recordatorio")]
    public Task<IActionResult> RemindPerson(int id, int payroll) => Run(async () =>
        Ok(new { success = true, data = await cards.DtoWithEmails(await cards.SendSignatureReminder(id, payroll.ToString())) }),
        "No se pudo enviar el recordatorio de firma.");

    [HttpPatch("{id:int}/participantes/{payroll:int}/marcar-firmada")]
    public Task<IActionResult> SignPerson(int id, int payroll) => Run(async () =>
        Ok(new { success = true, data = await cards.DtoWithEmails(await cards.SignParticipant(id, payroll.ToString(), Actor)) }),
        "No se pudo registrar la firma individual.");

    [HttpGet("{id:int}/participantes/{payroll:int}/pdf")]
    [HttpGet("{id:int}/participantes/{payroll:int}/pdf/{filename}")]
    public Task<IActionResult> PersonPdf(int id, int payroll, [FromQuery] bool historico = false, [FromQuery] int? ciclo = null, [FromRoute] string? filename = null, [FromQuery] bool archivoAnterior = false) => Run(async () => {
        if (!historico && !archivoAnterior && (await cards.UserPdfInfo(id, payroll.ToString(), ciclo, HttpContext.RequestAborted)).Referencia != null
            && !await HasRecoverableUserPdf(id, payroll.ToString(), ciclo, HttpContext.RequestAborted))
            throw new CartaException("Selecciona el PDF de esta persona desde el Explorador. El inventario conserva su referencia sin copiar el archivo.", 409, "PDF_USUARIO_REQUIERE_SELECCION");
        if (!historico && await LinkedPdfFile(id, payroll.ToString(), ciclo) is { } linked) return linked;
        if (ciclo.HasValue)
        {
            var previous = await cards.PreviousParticipantPdf(id, payroll.ToString(), ciclo.Value, historico, HttpContext.RequestAborted);
            var previousBytes = previous.Signed ?? await pdf.Render(previous.Snapshot);
            return SignedPdfFile((previousBytes, previous.Filename));
        }
        if (!historico && await cards.StoredSignedPdf(id, payroll.ToString(), HttpContext.RequestAborted) is { } signed) return SignedPdfFile(signed);
        var (snapshot, filename) = await cards.ParticipantPdf(id, payroll.ToString(), historico);
        var bytes = await pdf.Render(snapshot);
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(filename); Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers.CacheControl = "no-store";
        return File(bytes, "application/pdf");
    }, "No se pudo generar el PDF individual.");

    [HttpPatch("{id:int}/participantes/{payroll:int}/retirar")]
    public Task<IActionResult> Retire(int id, int payroll) => Run(async () => {
        var payload = await Payload();
        var reason = payload["motivo"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
        return Ok(new { success = true, data = await cards.DtoWithEmails(await cards.RetireParticipant(id, payroll.ToString(), reason, Actor)) });
    }, "No se pudo retirar al participante.");
}
