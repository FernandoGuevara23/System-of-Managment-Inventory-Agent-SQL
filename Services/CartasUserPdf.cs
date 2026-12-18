using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed record UserPdfReference(string Id, string Nombre, long Tamano, string Fecha, string Usuario);
public sealed record UserPdfContext(int CartaId, string? Payroll, int Ciclo, string Nombre,
    string Equipo, string Revision, bool PuedeConfirmar, string? FechaFirma,
    UserPdfReference? Referencia, bool ArchivoAnteriorDisponible);
public sealed record ConfirmUserPdfRequest(string? Payroll, int Ciclo, string? Revision,
    string? Nombre, long Tamano, bool Confirmar);

public sealed partial class CartasService
{
    private static void ArchiveUserPdfReference(JsonObject target)
    {
        if (target["pdf_usuario"] is not JsonObject previous) return;
        if (target["pdf_usuario_anteriores"] is not JsonArray) target["pdf_usuario_anteriores"] = new JsonArray();
        ((JsonArray)target["pdf_usuario_anteriores"]!).Add(previous.DeepClone());
        target.Remove("pdf_usuario");
    }

    private static bool HasUserPdf(JsonObject target) => target["pdf_usuario"] is JsonObject reference
        && S(reference["id"]) != "" && S(reference["nombre"]) != "";
    private static UserPdfReference? UserPdfDto(JsonObject target)
    {
        if (target["pdf_usuario"] is not JsonObject reference || S(reference["id"]) == "" || S(reference["nombre"]) == "") return null;
        return new(S(reference["id"]), S(reference["nombre"]),
            long.TryParse(S(reference["tamano"]), out var size) ? size : 0,
            S(reference["fecha"]), S(reference["usuario"]));
    }

    private static bool OwnerHasOriginalUserPdf(cartas_responsiva c, JsonObject s, string payroll) =>
        payroll == c.payroll_titular && HasUserPdf(s) && S(s["pdf_original"]?["tipo_carta"]) == "INDIVIDUAL";

    private static (JsonObject Target, string? Payroll, int Cycle) UserPdfTarget(
        cartas_responsiva c, JsonObject s, string? payroll, int? archivedCycle)
    {
        if (!Individual(s))
        {
            if (payroll != null || archivedCycle.HasValue) throw new CartaException("Esta carta conserva un documento grupal.", 409);
            return (s, null, 1);
        }
        payroll ??= c.payroll_titular;
        var person = Participant(s, payroll);
        if (archivedCycle.HasValue)
        {
            if (person["ciclos_anteriores"] is not JsonArray old || archivedCycle < 1 || archivedCycle > old.Count
                || old[archivedCycle.Value - 1] is not JsonObject previous)
                throw new CartaException("No existe esa participación anterior.", 404);
            return (previous, payroll, archivedCycle.Value);
        }
        return (person, payroll, int.TryParse(S(person["ciclo"]), out var cycle) ? cycle : 1);
    }

    private static string UserPdfRevision(cartas_responsiva c, JsonObject target, int cycle) => string.Join("|",
        cycle, c.estado, S(target["estado"]), S(target["pdf_usuario"]?["id"]),
        S(target["pdf_vinculado"]?["id"]), S(target["firma_archivo"]?["archivo_guardado"]),
        S(target["fecha_firma"]), S(target["fecha_envio"]), c.fecha_firma?.ToString("O") ?? "");

    public async Task<UserPdfContext> UserPdfInfo(int id, string? payroll, int? archivedCycle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var c = await Find(id); var s = ReadDelivery(c);
        var (target, resolvedPayroll, cycle) = UserPdfTarget(c, s, payroll, archivedCycle);
        var inherited = !archivedCycle.HasValue && resolvedPayroll != null && OwnerHasOriginalUserPdf(c, s, resolvedPayroll);
        var reference = UserPdfDto(target) ?? (inherited ? UserPdfDto(s) : null);
        var previousAvailable = HasStoredSignedPdf(target) || HasLinkedPdf(target)
            || !archivedCycle.HasValue && resolvedPayroll != null
            && (OwnerHasOriginalSignedPdf(c, s, resolvedPayroll) || OwnerHasOriginalLinkedPdf(c, s, resolvedPayroll));
        var identifier = Phone(c.device_type) ? S(s["numero_telefono"]) : c.hostname;
        if (string.IsNullOrWhiteSpace(identifier)) identifier = c.service_tag;
        return new(c.id, resolvedPayroll, cycle, resolvedPayroll == null ? c.nombre_titular : S(target["nombre"]),
            $"{identifier} · Service Tag {c.service_tag}", UserPdfRevision(c, target, cycle),
            !archivedCycle.HasValue && Active.Contains(c.estado) && !Retired(target) && S(target["estado"]) != "ENVIANDO"
                && (resolvedPayroll == null ? c.fecha_envio.HasValue : !string.IsNullOrWhiteSpace(S(target["fecha_envio"]))),
            resolvedPayroll == null ? c.fecha_firma?.ToString("O") : Null(S(target["fecha_firma"])),
            reference, previousAvailable);
    }

    public async Task<cartas_responsiva> ConfirmUserPdf(int id, ConfirmUserPdfRequest request, string actor, Stream content, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw new CartaException("Inicia sesión para registrar la firma.", 401);
        if (!request.Confirmar) throw new CartaException("Confirma que revisaste el PDF y la firma de esta persona.");
        var name = request.Nombre ?? "";
        if (name.Length is < 5 or > 255 || name != name.Trim() || name != Path.GetFileName(name)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(char.IsControl)
            || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new CartaException("Selecciona un nombre de archivo PDF válido, sin rutas.");
        if (request.Tamano < 10 || request.Tamano > 250L * 1024 * 1024)
            throw new CartaException("El PDF debe tener contenido y no superar 250 MB.");

        var temp = Path.Combine(Path.GetTempPath(), "carta-firmada-" + Guid.NewGuid().ToString("N") + ".pdf");
        string hash;
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await content.CopyToAsync(output, token);
            var info = new FileInfo(temp);
            if (info.Length != request.Tamano || info.Length < 10 || info.Length > 250L * 1024 * 1024)
                throw new CartaException("El PDF cambió de tamaño o supera el límite permitido.", 413);
            await using (var input = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            {
                var header = new byte[5]; await input.ReadExactlyAsync(header, token);
                if (System.Text.Encoding.ASCII.GetString(header) != "%PDF-") throw new CartaException("El archivo no contiene un PDF válido.", 400);
                input.Position = Math.Max(0, input.Length - 2048);
                var tail = new byte[(int)(input.Length - input.Position)]; await input.ReadExactlyAsync(tail, token);
                if (!System.Text.Encoding.ASCII.GetString(tail).Contains("%%EOF")) throw new CartaException("El PDF está incompleto o no es válido.", 400);
                input.Position = 0;
                hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input, token));
            }

            var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length];
            await gate.WaitAsync(token);
            try
            {
                var c = await Find(id); await db.Entry(c).ReloadAsync(token); var s = ReadDelivery(c);
                var (target, payroll, cycle) = UserPdfTarget(c, s, request.Payroll, null);
                if (!Active.Contains(c.estado) || Retired(target) || S(target["estado"]) == "ENVIANDO")
                    throw new CartaException("La carta está cerrada, la persona fue retirada o hay un envío en curso.", 409);
                if (payroll == null ? !c.fecha_envio.HasValue : string.IsNullOrWhiteSpace(S(target["fecha_envio"])))
                    throw new CartaException("Primero debes enviar la carta por correo antes de agregar el PDF firmado.", 409);
                if (cycle != request.Ciclo || request.Revision != UserPdfRevision(c, target, cycle))
                    throw new CartaException("La carta cambió. Cierra la ventana y vuelve a revisar el documento antes de confirmar.", 409);

                var previous = target["pdf_usuario"] as JsonObject;
                if (previous != null)
                {
                    if (target["pdf_usuario_anteriores"] is not JsonArray) target["pdf_usuario_anteriores"] = new JsonArray();
                    ((JsonArray)target["pdf_usuario_anteriores"]!).Add(previous.DeepClone());
                }
                var storageId = await signedFiles.Store(temp, hash, token);
                var now = DateTime.UtcNow;
                var alreadySigned = payroll == null ? c.fecha_firma.HasValue : DateTime.TryParse(S(target["fecha_firma"]), out _);
                target["pdf_usuario"] = new JsonObject {
                    ["id"] = storageId[..^4], ["nombre"] = name, ["tamano"] = request.Tamano,
                    ["fecha"] = now.ToString("O"), ["usuario"] = actor, ["origen"] = "CARGA_CONFIRMADA"
                };
                if (target["firma_archivo"] is JsonObject oldSigned)
                {
                    if (target["firmas_archivo_anteriores"] is not JsonArray) target["firmas_archivo_anteriores"] = new JsonArray();
                    ((JsonArray)target["firmas_archivo_anteriores"]!).Add(oldSigned.DeepClone());
                }
                target["firma_archivo"] = new JsonObject {
                    ["nombre"] = name, ["sha256"] = hash, ["fecha_archivado"] = now.ToString("O"),
                    ["archivo_guardado"] = storageId, ["carpeta"] = "", ["origen"] = "CARGA_USUARIO_CONFIRMADA",
                    ["archivo_asociado_por"] = actor, ["metodo"] = "CONFIRMACION_MANUAL"
                };
                if (target["pdf_vinculado"] is JsonObject oldLink)
                {
                    if (target["pdf_vinculos_anteriores"] is not JsonArray) target["pdf_vinculos_anteriores"] = new JsonArray();
                    ((JsonArray)target["pdf_vinculos_anteriores"]!).Add(oldLink.DeepClone());
                    target.Remove("pdf_vinculado");
                }
                if (payroll == null)
                {
                    c.estado = "FIRMADA";
                    c.fecha_firma ??= now;
                }
                else
                {
                    target["estado"] = "FIRMADA";
                    if (!alreadySigned) target["fecha_firma"] = now.ToString("O");
                    target["ultimo_error"] = null;
                    var active = Participants(s).OfType<JsonObject>().Where(p => !Retired(p)).ToArray();
                    var allSigned = active.All(p => S(p["estado"]) == "FIRMADA");
                    c.estado = allSigned ? "FIRMADA" : active.Any(p => S(p["fecha_envio"]) != "") ? "ENVIADO" : "SIN_ENVIAR";
                    c.fecha_firma = allSigned ? c.fecha_firma ?? active.Select(p => DateTime.TryParse(S(p["fecha_firma"]), out var date)
                        ? (DateTime?)date.ToUniversalTime() : null).Max() : null;
                }
                var detail = $"PDF firmado cargado y guardado en la carpeta permanente: {name}. "
                    + (alreadySigned ? "Fecha de firma original conservada." : "Firma confirmada por el administrador.");
                if (previous != null) detail += " Referencia anterior: " + S(previous["nombre"]);
                Event(target, "CARTA_PDF_USUARIO_CONFIRMADO", actor, detail);
                var movementDetail = $"Carta {id} · Nómina {payroll ?? c.payroll_titular}. " + detail;
                db.Movimientos_Equipos.Add(new Movimientos_Equipo {
                    Modulo = ModulosHistorial.Cartas, Service_Tag = c.service_tag, Hostname = c.hostname,
                    Accion = "CARTA_PDF_USUARIO_CONFIRMADO", Detalle = movementDetail[..Math.Min(1000, movementDetail.Length)],
                    Usuario = actor, Fecha = now
                });
                ValidateDeliveryIntegrity(c, s);
                c.datos_json = s.ToJsonString();
                try { await db.SaveChangesAsync(token); }
                catch (DbUpdateConcurrencyException) { throw new CartaException("La carta cambió durante la confirmación. Actualiza su estado antes de continuar.", 409); }
                return c;
            }
            finally { gate.Release(); }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

}
