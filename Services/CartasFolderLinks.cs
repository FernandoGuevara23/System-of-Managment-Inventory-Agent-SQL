using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed partial class CartasService
{
    private static bool HasLinkedPdf(JsonObject target) => target["pdf_vinculado"] is JsonObject link && S(link["nombre"]) != "" && S(link["carpeta"]) != "";
    private static bool HasAssociatedPdf(JsonObject target) => HasStoredSignedPdf(target) || HasLinkedPdf(target);
    private static JsonObject? LinkDto(JsonObject target) => target["pdf_vinculado"] is JsonObject link ? new JsonObject {
        ["id"] = S(link["id"]), ["nombre"] = S(link["nombre"]), ["fecha"] = S(link["fecha"]), ["usuario"] = S(link["usuario"])
    } : null;
    private static bool OwnerHasOriginalLinkedPdf(cartas_responsiva c, JsonObject s, string payroll) =>
        payroll == c.payroll_titular && HasLinkedPdf(s) && S(s["pdf_original"]?["tipo_carta"]) == "INDIVIDUAL";

    private static JsonObject DocumentTarget(cartas_responsiva c, JsonObject s, string? payroll)
    {
        if (Individual(s))
        {
            var person = Participant(s, payroll ?? c.payroll_titular);
            if (!HasAssociatedPdf(person) && (OwnerHasOriginalSignedPdf(c, s, S(person["payroll"])) || OwnerHasOriginalLinkedPdf(c, s, S(person["payroll"])))) return s;
            return person;
        }
        if (payroll != null) throw new CartaException("La carta conserva un documento grupal. Actualiza su gestión antes de vincular por persona.", 409);
        return s;
    }

    public async Task<FolderPdfSelection?> LinkedPdf(int id, string? payroll, int? cycle, CancellationToken token, bool originalDocument = false)
    {
        token.ThrowIfCancellationRequested();
        var c = await Find(id); var s = ReadDelivery(c);
        // The main document route must keep serving an existing group copy after conversion to per-person tracking.
        if (!originalDocument && payroll == null && !cycle.HasValue && HasStoredSignedPdf(s) && !HasLinkedPdf(s)) return null;
        var target = originalDocument ? s : DocumentTarget(c, s, payroll);
        if (cycle.HasValue)
        {
            if (payroll == null) throw new CartaException("Selecciona el participante del documento anterior.");
            var person = Participant(s, payroll);
            var old = person["ciclos_anteriores"] as JsonArray;
            if (old == null || cycle < 1 || cycle > old.Count || old[cycle.Value - 1] is not JsonObject archived)
                throw new CartaException("No existe esa participación anterior.", 404);
            target = archived;
        }
        if (!HasLinkedPdf(target)) return null;
        return new(S(target["pdf_vinculado"]?["nombre"]), S(target["pdf_vinculado"]?["carpeta"]));
    }

    public async Task<cartas_responsiva> LinkFolderPdf(int id, string? payroll, int cycle, string previousLink,
        FolderPdfSelection file, string actor, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw new CartaException("Inicia sesión para vincular el documento.", 401);
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length]; await gate.WaitAsync(token);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            var c = await Find(id); await db.Entry(c).ReloadAsync(token); var s = ReadDelivery(c);
            if (c.estado == "CERRADA") throw new CartaException("La entrega está cerrada y no admite cambios de documentos.", 409);
            var linkedPayroll = Individual(s) ? payroll ?? c.payroll_titular : payroll;
            var target = DocumentTarget(c, s, linkedPayroll);
            if (linkedPayroll != null)
            {
                var person = Participant(s, linkedPayroll);
                var currentCycle = int.TryParse(S(person["ciclo"]), out var parsed) ? parsed : 1;
                if (cycle != currentCycle || Retired(person)) throw new CartaException("La participación cambió o fue retirada. Actualiza la entrega antes de vincular.", 409);
                if (S(person["estado"]) == "ENVIANDO") throw new CartaException("Espera a que termine el envío antes de vincular el PDF.", 409);
            }
            if (S(target["pdf_vinculado"]?["id"]) != previousLink) throw new CartaException("El vínculo cambió desde que abriste la ventana. Actualiza la carta y vuelve a seleccionar.", 409);

            // A reference is identified only by folder + filename, never by a PDF fingerprint.
            // Check archived cycles as well so a prior delivery cannot silently supply another person's document.
            var rows = await db.cartas_responsivas.AsNoTracking().Select(row => new { row.id, row.datos_json }).ToListAsync(token);
            foreach (var row in rows)
            {
                JsonObject? snapshot;
                try { snapshot = JsonNode.Parse(row.datos_json ?? "{}") as JsonObject; }
                catch (System.Text.Json.JsonException) { throw new CartaException("Hay una carta con datos inválidos. Revisa la integridad antes de vincular documentos.", 409); }
                if (snapshot == null) continue;
                foreach (var binding in FolderBindings(snapshot))
                {
                    if (!SameFile(binding.Link, file)) continue;
                    var isCurrent = row.id == c.id && binding.Payroll == (ReferenceEquals(target, s) ? null : linkedPayroll) && !binding.Archived;
                    if (!isCurrent) throw new CartaException("Ese archivo ya está vinculado a otra carta o participación. Elige el documento correspondiente.", 409);
                    if (S(binding.Link["id"]) != previousLink) throw new CartaException("Ese archivo ya está vinculado a otra carta o participación. Elige el documento correspondiente.", 409);
                }
            }
            var oldLink = target["pdf_vinculado"] as JsonObject;
            var sameLink = oldLink != null && SameFile(oldLink, file);
            var signaturePerson = linkedPayroll == null ? null : Participant(s, linkedPayroll);
            var alreadySigned = signaturePerson == null ? c.fecha_firma.HasValue : DateTime.TryParse(S(signaturePerson["fecha_firma"]), out _);
            if (sameLink && alreadySigned) return c;
            if (oldLink != null && !sameLink)
            {
                if (target["pdf_vinculos_anteriores"] is not JsonArray) target["pdf_vinculos_anteriores"] = new JsonArray();
                ((JsonArray)target["pdf_vinculos_anteriores"]!).Add(oldLink.DeepClone());
            }
            if (HasStoredSignedPdf(target) && target["firma_archivo"] is JsonObject signedFile)
            {
                if (target["firmas_archivo_anteriores"] is not JsonArray) target["firmas_archivo_anteriores"] = new JsonArray();
                ((JsonArray)target["firmas_archivo_anteriores"]!).Add(signedFile.DeepClone());
                target.Remove("firma_archivo");
            }
            if (!sameLink) target["pdf_vinculado"] = new JsonObject {
                ["id"] = Guid.NewGuid().ToString("N"), ["nombre"] = file.Name, ["carpeta"] = file.Folder,
                ["fecha"] = DateTime.UtcNow.ToString("O"), ["usuario"] = actor
            };
            var signedAt = DateTime.UtcNow;
            var signedAtText = signedAt.ToString("O");
            if (linkedPayroll == null)
            {
                // The entity column is authoritative; the snapshot may contain an older creation state.
                c.estado = "FIRMADA";
                c.fecha_firma ??= signedAt;
                if (!alreadySigned) Event(s, "FIRMA_REGISTRADA", actor, "Firma confirmada por el administrador al vincular el PDF; no requiere envío previo.");
            }
            else
            {
                var person = Participant(s, linkedPayroll);
                if (!alreadySigned) person["fecha_firma"] = signedAtText;
                person["estado"] = "FIRMADA";
                person["ultimo_error"] = null;
                if (!alreadySigned) Event(person, "FIRMA_REGISTRADA", actor, "Firma confirmada por el administrador al vincular el PDF; no requiere envío previo.");
            }
            if (Individual(s))
            {
                var activePeople = Participants(s).OfType<JsonObject>().Where(p => !Retired(p)).ToArray();
                var allSigned = activePeople.All(p => S(p["estado"]) == "FIRMADA");
                c.estado = allSigned ? "FIRMADA" : activePeople.Any(p => S(p["fecha_envio"]) != "") ? "ENVIADO" : "SIN_ENVIAR";
                c.fecha_firma = allSigned ? c.fecha_firma ?? activePeople.Select(p => DateTime.TryParse(S(p["fecha_firma"]), out var date) ? (DateTime?)date.ToUniversalTime() : null).Max() : null;
            }
            var detail = $"PDF firmado vinculado por referencia · Carta {id} · Nómina {linkedPayroll ?? c.payroll_titular} · Archivo: {file.Name}. "
                + (alreadySigned ? "Fecha de firma original conservada." : "Firma confirmada por el administrador sin requerir envío previo de correo.");
            if (oldLink != null) detail += " Vínculo anterior: " + S(oldLink["nombre"]);
            Event(target, "CARTA_PDF_VINCULADO", actor, detail);
            if (ReferenceEquals(target, s) && linkedPayroll != null) Event(Participant(s, linkedPayroll), "CARTA_PDF_VINCULADO", actor, detail);
            db.Movimientos_Equipos.Add(new Movimientos_Equipo {
                Modulo = ModulosHistorial.Cartas,
                Service_Tag = c.service_tag, Hostname = c.hostname, Accion = "CARTA_PDF_VINCULADO",
                Detalle = detail[..Math.Min(1000, detail.Length)], Usuario = actor, Fecha = DateTime.UtcNow
            });
            ValidateDeliveryIntegrity(c, s);
            c.datos_json = s.ToJsonString(); // Do not invent a send date or alter a previous signature date.
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { throw new CartaException("La entrega cambió durante la operación. Actualiza antes de volver a vincular.", 409); }
            await transaction.CommitAsync(token);
            return c;
        }
        finally { gate.Release(); }
    }

    private static bool SameFile(JsonObject link, FolderPdfSelection file) =>
        S(link["carpeta"]).Equals(file.Folder, StringComparison.OrdinalIgnoreCase) && S(link["nombre"]).Equals(file.Name, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(JsonObject Link, string? Payroll, bool Archived)> FolderBindings(JsonObject snapshot)
    {
        IEnumerable<(JsonObject Link, string? Payroll, bool Archived)> From(JsonObject node, string? payroll, bool archived)
        {
            if (node["pdf_vinculado"] is JsonObject link) yield return (link, payroll, archived);
            if (node["firma_archivo"] is JsonObject stored && S(stored["archivo_guardado"]) != "" && S(stored["carpeta"]) != "" && S(stored["nombre"]) != "")
                yield return (stored, payroll, archived);
            if (node["pdf_vinculos_anteriores"] is JsonArray previous)
                foreach (var old in previous.OfType<JsonObject>()) yield return (old, payroll, true);
        }
        foreach (var binding in From(snapshot, null, false)) yield return binding;
        if (snapshot["participantes"] is JsonArray people)
            foreach (var person in people.OfType<JsonObject>())
            {
                var payroll = S(person["payroll"]);
                foreach (var binding in From(person, payroll, false)) yield return binding;
                if (person["ciclos_anteriores"] is JsonArray cycles)
                    foreach (var cycle in cycles.OfType<JsonObject>())
                        foreach (var binding in From(cycle, payroll, true)) yield return binding;
            }
    }
}
