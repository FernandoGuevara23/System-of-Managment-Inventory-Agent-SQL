using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed record PendingFileSignature(int CartaId, string? Payroll, string Filename, DateTime SentAt, string Snapshot,
    bool AlreadySigned = false, string PreviousHash = "")
{
    public string Owner => CartaId + ":" + (Payroll ?? "principal");
}

public sealed partial class CartasService
{
    private static bool HasStoredSignedPdf(JsonObject target) => S(target["firma_archivo"]?["archivo_guardado"]) != "";

    private static bool OwnerHasOriginalSignedPdf(cartas_responsiva c, JsonObject s, string payroll) =>
        payroll == c.payroll_titular && HasStoredSignedPdf(s) && S(s["pdf_original"]?["tipo_carta"]) == "INDIVIDUAL";

    public async Task<cartas_responsiva> AttachSignedPdf(int id, string? payroll, string filename, string folder, Stream content, string actor, CancellationToken token)
    {
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length];
        await gate.WaitAsync(token);
        try
        {
            var c = await Find(id);
            await db.Entry(c).ReloadAsync(token);
            if (c.estado == "CERRADA") throw new CartaException("La entrega está cerrada y no admite cambios.", 409);
            if (string.IsNullOrWhiteSpace(filename) || filename != Path.GetFileName(filename)
                || !Path.GetExtension(filename).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                throw new CartaException("El nombre del archivo PDF no es válido.", 400);
           
            var s = ReadDelivery(c);
            var individual = Individual(s);
            var targetPayroll = individual ? payroll ?? c.payroll_titular : payroll;
            if (individual && targetPayroll == null) throw new CartaException("Selecciona a la persona para asociar el PDF firmado.", 409);
            if (!individual && targetPayroll != null) throw new CartaException("Esta carta no tiene seguimiento por participante.", 409);
            var target = targetPayroll == null ? s : Participant(s, targetPayroll);
            if (targetPayroll != null && Retired(target)) throw new CartaException("La persona fue retirada de la entrega.", 409);
            if (individual ? string.IsNullOrWhiteSpace(S(target["fecha_envio"])) : !c.fecha_envio.HasValue)
                throw new CartaException("Primero debes enviar la carta por correo antes de agregar el PDF firmado.", 409);
            if (HasStoredSignedPdf(target)) throw new CartaException("Esta carta ya tiene un PDF firmado guardado.", 409);
            if (HasUserPdf(target))
            {
                ArchiveUserPdfReference(target);
                if (target["firma_archivo"] is JsonObject legacy) target.Remove("firma_archivo");
            }
            else if (targetPayroll != null && OwnerHasOriginalUserPdf(c, s, targetPayroll))
            {
                ArchiveUserPdfReference(s);
                if (s["firma_archivo"] is JsonObject legacy) s.Remove("firma_archivo");
            }

            var temp = Path.Combine(Path.GetTempPath(), "carta-firmada-" + Guid.NewGuid().ToString("N") + ".pdf");
            string storageId;
            string hash;
            try
            {
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    await content.CopyToAsync(output, token);
                var info = new FileInfo(temp);
                if (info.Length < 10 || info.Length > 250L * 1024 * 1024) throw new CartaException("El PDF debe contener información y no superar el límite permitido.", 413);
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
                storageId = await signedFiles.Store(temp, hash, token);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }

            var now = DateTime.UtcNow;
            target["firma_archivo"] = new JsonObject {
                ["nombre"] = filename, ["sha256"] = hash, ["fecha_archivado"] = now.ToString("O"),
                ["archivo_guardado"] = storageId, ["carpeta"] = folder, ["origen"] = string.IsNullOrWhiteSpace(folder) ? "EXPLORADOR_USUARIO" : "CARPETA_SERVIDOR",
                ["archivo_asociado_por"] = actor, ["metodo"] = "CARGA_DIRECTA"
            };
            if (individual)
            {
                target["estado"] = "FIRMADA";
                target["fecha_firma"] = now.ToString("O");
                Event(target, "CARTA_FIRMADA_CARGA_DIRECTA", actor, $"PDF firmado cargado directamente: {filename}");
                s["envios_bloqueados_por_pdf"] = true;
                await SaveDelivery(c, s);
            }
            else
            {
                c.estado = "FIRMADA";
                c.fecha_firma = now;
                c.datos_json = s.ToJsonString();
                await db.SaveChangesAsync(token);
            }
            return c;
        }
        finally { gate.Release(); }
    }

    public async Task<(byte[] Bytes, string Filename)?> StoredSignedPdf(int id, string? payroll, CancellationToken token)
    {
        var c = await Find(id); var s = ReadDelivery(c);
        var target = payroll != null ? Participant(s, payroll) : s;
        if (payroll == null && Individual(s))
        {
            var owner = Participant(s, c.payroll_titular);
            if (HasStoredSignedPdf(owner)) target = owner;
        }
        if (payroll != null && !HasStoredSignedPdf(target) && OwnerHasOriginalSignedPdf(c, s, payroll)) target = s;
        if (HasLinkedPdf(target)) return null;
        if (!HasStoredSignedPdf(target)) return null;
        var metadata = (JsonObject)target["firma_archivo"]!;
        var bytes = await signedFiles.Read(S(metadata["archivo_guardado"]), S(metadata["sha256"]), token);
        return (bytes, S(metadata["nombre"]));
    }

    public async Task<(List<PendingFileSignature> Pending, Dictionary<string, HashSet<string>> Used, HashSet<string> LinkedFiles)> FileSignatureCandidates(CancellationToken token, bool includeSigned = false)
    {
        var rows = await db.cartas_responsivas.AsNoTracking().ToListAsync(token);
        var pending = new List<PendingFileSignature>();
        var used = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var linkedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in rows)
        {
            var s = ReadDelivery(c);
            foreach (var binding in FolderBindings(s))
                if (S(binding.Link["carpeta"]) != "" && S(binding.Link["nombre"]) != "")
                    linkedFiles.Add(Path.Combine(S(binding.Link["carpeta"]), S(binding.Link["nombre"])));
            void Remember(JsonObject obj, string owner)
            {
                var hash = S(obj["firma_archivo"]?["sha256"]);
                if (hash == "") return;
                if (!used.TryGetValue(hash, out var owners)) used[hash] = owners = new();
                owners.Add(owner);
            }
            Remember(s, c.id + ":principal");
            if (Individual(s)) foreach (var person in Participants(s).OfType<JsonObject>())
            {
                Remember(person, c.id + ":" + S(person["payroll"]));
                if (person["ciclos_anteriores"] is JsonArray cycles)
                    foreach (var old in cycles.OfType<JsonObject>())
                        Remember(old, c.id + ":" + S(person["payroll"]) + ":anterior:" + S(old["ciclo"]));
            }
            if (!Active.Contains(c.estado) && !(includeSigned && c.estado == "CERRADA")) continue;
            if (Individual(s))
            {
                foreach (var person in Participants(s).OfType<JsonObject>().Where(p => !Retired(p) && !HasAssociatedPdf(p)))
                {
                    if (OwnerHasOriginalSignedPdf(c, s, S(person["payroll"])) || OwnerHasOriginalLinkedPdf(c, s, S(person["payroll"])) || OwnerHasOriginalUserPdf(c, s, S(person["payroll"]))) continue;
                    var state = S(person["estado"]);
                    var alreadySigned = state == "FIRMADA";
                    if (!(alreadySigned && includeSigned) && !(c.estado != "CERRADA" && state == "ENVIADO")) continue;
                    var sent = DateTime.TryParse(S(person["fecha_envio"]), out var sentAt) ? sentAt.ToUniversalTime() : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
                    pending.Add(new(c.id, S(person["payroll"]), CartaPdf.ParticipantFilename(s, person), sent, c.datos_json!, alreadySigned, S(person["firma_archivo"]?["sha256"])));
                }
            }
            else if (!HasAssociatedPdf(s))
            {
                var alreadySigned = c.estado == "FIRMADA" || (c.estado == "CERRADA" && c.fecha_firma.HasValue);
                if (c.estado == "ENVIADO" || (includeSigned && alreadySigned))
                    pending.Add(new(c.id, null, CartaPdf.Filename(await Snapshot(c)), c.fecha_envio.HasValue ? DateTime.SpecifyKind(c.fecha_envio.Value, DateTimeKind.Utc) : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), c.datos_json ?? "", alreadySigned, S(s["firma_archivo"]?["sha256"])));
            }
        }
        return (pending, used, linkedFiles);
    }

    public async Task<string?> SignFromFile(PendingFileSignature candidate, string hash, string folder, string? requestedBy, CancellationToken token, bool confirmedExisting = false)
    {
        var gate = DeliveryLocks[(candidate.CartaId & int.MaxValue) % DeliveryLocks.Length];
        await gate.WaitAsync(token);
        try
        {
            if ((confirmedExisting || candidate.AlreadySigned) && string.IsNullOrWhiteSpace(requestedBy))
                throw new CartaException("Falta el administrador que confirmó la incorporación del archivo.", 409);
            var c = await Find(candidate.CartaId); await db.Entry(c).ReloadAsync(token);
            if ((!Active.Contains(c.estado) && !(candidate.AlreadySigned && c.estado == "CERRADA")) || (c.datos_json ?? "") != candidate.Snapshot) return null;
            var s = ReadDelivery(c);
            JsonObject target;
            if (candidate.Payroll != null)
            {
                if (!Individual(s)) return null;
                target = Participant(s, candidate.Payroll);
                if (Retired(target) || (candidate.AlreadySigned ? S(target["estado"]) != "FIRMADA" : S(target["estado"]) is not ("ENVIADO" or "SIN_ENVIAR"))) return null;
            }
            else
            {
                if (Individual(s)) return null;
                if (candidate.AlreadySigned ? c.estado != "FIRMADA" && !(c.estado == "CERRADA" && c.fecha_firma.HasValue) : c.estado is not ("ENVIADO" or "SIN_ENVIAR")) return null;
                target = s;
            }
            if (HasAssociatedPdf(target)) return null;
            var previousHash = S(target["firma_archivo"]?["sha256"]);
            if (previousHash != "" && !previousHash.Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new CartaException("El archivo no coincide con el PDF que registró la firma anterior. Requiere revisión; no se reemplazó la evidencia.", 409);
            var payroll = candidate.Payroll ?? c.payroll_titular;
            if (!candidate.AlreadySigned)
            {
                var equipment = await db.Equipos.AsNoTracking().FirstOrDefaultAsync(e => e.Service_Tag == c.service_tag, token);
                if (equipment?.Payroll?.ToString() != c.payroll_titular) return null;
                if (!int.TryParse(payroll, out var number) || !await db.Empleados.AnyAsync(e => e.Payroll == number && e.Estado, token)) return null;
            }
       
            if (s["pdf_original"] is not JsonObject) s["pdf_original"] = s.DeepClone();
            if (Path.GetFileName(candidate.Filename) != candidate.Filename) throw new CartaException("Nombre de archivo no valido.", 409);
            var storageId = await signedFiles.Store(Path.Combine(folder, candidate.Filename), hash, token);
            var now = DateTime.UtcNow;
            var actor = string.IsNullOrWhiteSpace(requestedBy) ? "Sistema" : requestedBy.Trim();
            var metadata = target["firma_archivo"] is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject {
                ["nombre"] = candidate.Filename, ["carpeta"] = folder, ["sha256"] = hash,
                ["fecha_deteccion"] = now.ToString("O"), ["solicitado_por"] = requestedBy,
                ["metodo"] = confirmedExisting ? "ARCHIVO_PREEXISTENTE_CONFIRMADO" : "ARCHIVO_REVISADO_POR_ADMINISTRADOR",
                ["preexistente_confirmado"] = confirmedExisting, ["confirmado_por"] = confirmedExisting ? requestedBy : null
            };
            metadata["archivo_guardado"] = storageId; metadata["fecha_archivado"] = now.ToString("O");
            metadata["archivo_asociado_por"] = requestedBy ?? actor;
            target["firma_archivo"] = metadata;
            const string action = "CARTA_AGREGADA_CARPETA";
            var snapshot = JsonNode.Parse(c.datos_json ?? "{}") as JsonObject ?? new JsonObject();
            var phone = Phone(c.device_type);
            var identifier = phone ? Pick(snapshot, "numero_telefono", "Numero_Telefono") : Pick(snapshot, "hostname", "Hostname");
            if (identifier == "") identifier = c.service_tag;
            var detail = $"Carta firmada · {(phone ? "Teléfono" : "Hostname")}: {identifier} · Nómina {payroll} · Archivo: {candidate.Filename}.";
            db.Movimientos_Equipos.Add(new Movimientos_Equipo {
                Modulo = ModulosHistorial.Cartas,
                Service_Tag = c.service_tag, Hostname = c.hostname, Accion = action,
                Detalle = detail[..Math.Min(detail.Length, 1000)], Usuario = actor, Fecha = now
            });
            if (candidate.Payroll != null)
                Event(target, "CARTA_AGREGADA_CARPETA", actor, detail);
            if (candidate.AlreadySigned)
            {
              
                c.datos_json = s.ToJsonString(); await db.SaveChangesAsync(token);
            }
            else if (candidate.Payroll != null)
            {
                target["estado"] = "FIRMADA"; target["fecha_firma"] = now.ToString("O");
                await SaveDelivery(c, s);
            }
            else
            {
                c.estado = "FIRMADA"; c.fecha_firma = now; c.datos_json = s.ToJsonString();
                await db.SaveChangesAsync(token);
            }
            return c.datos_json;
        }
        finally { gate.Release(); }
    }
}
