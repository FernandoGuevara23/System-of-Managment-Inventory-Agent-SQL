using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed partial class CartasService
{
   
    private static readonly SemaphoreSlim[] DeliveryLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static JsonObject ReadDelivery(cartas_responsiva c)
    {
        JsonObject snapshot;
        try { snapshot = JsonNode.Parse(c.datos_json ?? "{}") as JsonObject ?? new(); }
        catch (System.Text.Json.JsonException) { throw new CartaException("Los datos guardados de la carta no son válidos. No se modificó la entrega.", 409); }
        ValidateDeliveryIntegrity(c, snapshot);
        return snapshot;
    }
    private static void ValidateDeliveryIntegrity(cartas_responsiva c, JsonObject s)
    {
        if (!Individual(s)) return;
        void Invalid() => throw new CartaException("La entrega tiene datos inconsistentes de participantes, titular o estados. Revísala antes de continuar; no se corrigieron datos automáticamente.", 409);
        if (S(s["service_tag"]) != c.service_tag || S(s["payroll_titular"]) != c.payroll_titular) Invalid();
        var people = Participants(s).OfType<JsonObject>().ToArray();
        if (people.Length != Participants(s).Count || people.Length == 0 || people.Count(p => S(p["payroll"]) == c.payroll_titular) != 1) Invalid();
        var original = new List<JsonObject>();
        if (s["titular"] is JsonObject owner && S(owner["payroll"]) == c.payroll_titular) original.Add(owner); else Invalid();
        original.AddRange(RegisteredCoResponsibilities(c, s).OfType<JsonObject>());
        var seen = new HashSet<string>();
        foreach (var person in people)
        {
            var payroll = S(person["payroll"]);
            if (payroll == "" || !seen.Add(payroll) || S(person["nombre"]) == "") Invalid();
            var source = original.FirstOrDefault(p => S(p["payroll"]) == payroll);
            if (source == null || S(source["nombre"]) != S(person["nombre"])) Invalid();
            if (S(person["rol"]) != (payroll == c.payroll_titular ? "TITULAR" : "COMPARTIDO")) Invalid();
            if (!new[] { "SIN_ENVIAR", "ENVIANDO", "ENVIADO", "FIRMADA", "ERROR_ENVIO", "RETIRADO" }.Contains(S(person["estado"]))) Invalid();
            if (S(person["estado"]) == "ENVIADO" && !DateTime.TryParse(S(person["fecha_envio"]), out _)) Invalid();
            if (S(person["estado"]) == "FIRMADA" && !DateTime.TryParse(S(person["fecha_firma"]), out _)) Invalid();
            if (S(person["estado"]) == "FIRMADA" && !DateTime.TryParse(S(person["fecha_envio"]), out _)
                && !HasAssociatedPdf(s) && !HasAssociatedPdf(person)) Invalid();
            if (Retired(person) && (S(person["estado"]) != "RETIRADO" || !DateTime.TryParse(S(person["fecha_retiro"]), out _) || S(person["motivo_retiro"]) == "")) Invalid();
            if (payroll == c.payroll_titular && Retired(person)) Invalid();
        }
        var registered = original.Select(p => S(p["payroll"])).ToArray();
        if (!seen.SetEquals(registered) || original.Count != people.Length)
        {
            var missing = registered.Except(seen).ToArray();
            var extra = seen.Except(registered).ToArray();
            var duplicates = registered.GroupBy(p => p).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
            var details = new List<string> { $"Carta #{c.id}: {people.Length} participantes y {original.Count} registros de titular/compartidos" };
            if (missing.Length > 0) details.Add("nóminas sin seguimiento: " + string.Join(", ", missing));
            if (extra.Length > 0) details.Add("nóminas sin registro de incorporación: " + string.Join(", ", extra));
            if (duplicates.Length > 0) details.Add("nóminas duplicadas en registros: " + string.Join(", ", duplicates));
            throw new CartaException(string.Join("; ", details) + ". No se modificaron datos; revisa la integridad de la entrega.", 409);
        }
    }
    private static bool Individual(JsonObject s) => S(s["seguimiento_version"]) == "2";
    private static JsonArray Participants(JsonObject s) => s["participantes"] as JsonArray
        ?? throw new CartaException("La entrega no tiene seguimiento individual.", 409);
    private static void InitializeParticipants(JsonObject s)
    {
        if (S(s["tipo_carta"]) != "COMPARTIDA") return;
        var people = new List<JsonObject> { (JsonObject)s["titular"]! };
        people.AddRange(((JsonArray)s["co_responsables"]!).OfType<JsonObject>());
        s["seguimiento_version"] = 2;
        s["participantes"] = new JsonArray(people.Select((person, index) => (JsonNode)new JsonObject {
            ["payroll"] = S(person["payroll"]), ["nombre"] = S(person["nombre"]), ["correo"] = S(person["correo"]),
            ["rol"] = index == 0 ? "TITULAR" : "COMPARTIDO", ["estado"] = "SIN_ENVIAR",
            ["fecha_envio"] = null, ["fecha_firma"] = null, ["ultimo_error"] = null, ["historial"] = new JsonArray()
        }).ToArray());
    }
    private static JsonArray ParticipantDtos(cartas_responsiva c, JsonObject s)
    {
        var result = Individual(s) ? (JsonArray)Participants(s).DeepClone() : LegacyParticipants(c, s);
        foreach (var participant in result.OfType<JsonObject>())
        {
            participant["pdf_firmado_disponible"] = HasStoredSignedPdf(participant) || OwnerHasOriginalSignedPdf(c, s, S(participant["payroll"]));
            participant["pdf_vinculado"] = LinkDto(participant) ?? (OwnerHasOriginalLinkedPdf(c, s, S(participant["payroll"])) ? LinkDto(s) : null);
            var manual = UserPdfDto(participant) ?? (OwnerHasOriginalUserPdf(c, s, S(participant["payroll"])) ? UserPdfDto(s) : null);
            participant["pdf_usuario"] = manual == null ? null : System.Text.Json.JsonSerializer.SerializeToNode(manual, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            participant["nombre_archivo"] = Individual(s) ? CartaPdf.ParticipantFilename(s, participant) : CartaPdf.Filename(s);
            participant["estado_individual"] = S(participant["estado"]);
            if (c.estado == "CERRADA" && !Retired(participant)) participant["estado"] = "CERRADA";
        }
        return result;
    }
    private static JsonObject Participant(JsonObject s, string payroll) =>
        Participants(s).OfType<JsonObject>().FirstOrDefault(p => S(p["payroll"]) == payroll)
        ?? throw new CartaException("El empleado no pertenece a esta entrega.", 404);
    private static void EnsureOpen(cartas_responsiva c, JsonObject s)
    {
        if (!Individual(s)) throw new CartaException("Las cartas anteriores conservan su gestión original.", 409);
        if (c.estado == "CERRADA") throw new CartaException("La entrega está cerrada.", 409);
    }
    private static void Event(JsonObject person, string action, string? actor, string? detail = null)
    {
        if (person["historial"] is not JsonArray) person["historial"] = new JsonArray();
        ((JsonArray)person["historial"]!).Add(new JsonObject {
            ["accion"] = action, ["fecha"] = DateTime.UtcNow.ToString("O"), ["usuario"] = actor, ["detalle"] = detail
        });
    }
    private async Task SaveDelivery(cartas_responsiva c, JsonObject s)
    {
        ValidateDeliveryIntegrity(c, s);
        var people = Participants(s).OfType<JsonObject>().Where(p => !Retired(p)).ToArray();
        if (c.estado != "CERRADA")
        {
            c.estado = people.All(p => S(p["estado"]) == "FIRMADA") ? "FIRMADA"
                : people.Any(p => S(p["fecha_envio"]) != "") ? "ENVIADO" : "SIN_ENVIAR";
            c.fecha_envio = people.Select(p => DateTime.TryParse(S(p["fecha_envio"]), out var date) ? (DateTime?)date.ToUniversalTime() : null).Max();
            c.fecha_firma = c.estado == "FIRMADA" ? people.Where(p => S(p["estado"]) == "FIRMADA")
                .Select(p => DateTime.TryParse(S(p["fecha_firma"]), out var date) ? (DateTime?)date.ToUniversalTime() : null).Max() : null;
        }
        if (c.estado != "CERRADA") c.tipo_carta = CurrentType(c, s);

        c.datos_json = s.ToJsonString();
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { throw new CartaException("La entrega cambió durante la operación. Actualiza el detalle antes de continuar.", 409); }
    }
    public async Task<(JsonObject Snapshot, string Filename)> ParticipantPdf(int id, string payroll, bool historico = false)
    {
        var c = await Find(id); var s = ReadDelivery(c);
        if (!Individual(s)) throw new CartaException("Esta carta no tiene documentos individuales.", 409);
        var person = Participant(s, payroll);
        if (Retired(person) && !historico) throw new CartaException("El participante fue retirado. Consulta su PDF histórico.", 409);
        var document = PdfVersion(c, s, historico);
        if (!historico) document["estado"] = c.estado == "CERRADA" ? "CERRADA" : S(person["estado"]);
        document["payroll_firmante_cache"] = payroll;

        if (!historico || S(document["formato_participante_version"]) is "2" or "3")
        {
            var employee = payroll == c.payroll_titular ? s["titular"] as JsonObject
                : RegisteredCoResponsibilities(c, s).OfType<JsonObject>().FirstOrDefault(p => S(p["payroll"]) == payroll);
            if (employee == null) throw new CartaException("No se encontraron los datos originales del empleado para su carta.", 409);
            document["empleado_pdf"] = employee.DeepClone();
      
            var omitOwnerNote = payroll == c.payroll_titular
                && (!historico || S(document["formato_participante_version"]) == "3");
            document["notas_pdf"] = omitOwnerNote ? "" : OwnerNotes(s);
        }
        ((JsonObject)document["firmas"]!)["empleado"] = S(person["nombre"]);
        return (document, CartaPdf.ParticipantFilename(s, person));
    }
    public async Task<cartas_responsiva> SendParticipant(int id, string payroll, bool confirm, string? actor)
    {
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length];
        await gate.WaitAsync();
        try
        {
            var c = await Find(id); await db.Entry(c).ReloadAsync();
            await SendPerson(c, payroll, confirm, actor);
            return c;
        }
        finally { gate.Release(); }
    }
    private async Task SendPerson(cartas_responsiva c, string payroll, bool confirm, string? actor)
    {
        var s = ReadDelivery(c); EnsureOpen(c, s); var person = Participant(s, payroll);
        if (S(s["envios_bloqueados_por_pdf"]) == "true") throw new CartaException("La entrega tiene un PDF firmado vinculado; todos los envíos están bloqueados.", 409);
        if (Retired(person)) throw new CartaException("La persona fue retirada de esta entrega; no puede recibir nuevos envíos.", 409);
        var state = S(person["estado"]);
        if (state == "FIRMADA") throw new CartaException("La carta de esta persona ya está firmada.", 409);
        if (state != "SIN_ENVIAR" && !confirm)
            throw new CartaException("Verifica si la persona recibió el correo antes de confirmar un reenvío.", 409, "REQUIERE_CONFIRMACION_REENVIO");
   
        var employee = int.TryParse(payroll, out var number)
            ? await db.Empleados.AsNoTracking().FirstOrDefaultAsync(e => e.Payroll == number) : null;
        string address;
        try { address = ValidCurrentEmail(employee, payroll); }
        catch (CartaException e)
        {
            person["ultimo_error"] = e.Message;
            Event(person, "CORREO_INVALIDO", actor);
            await SaveDelivery(c, s);
            throw;
        }
        var (document, filename) = await ParticipantPdf(c.id, payroll);
        byte[] bytes;
        try { bytes = await pdf.Render(document); }
        catch (Exception)
        {
            person["ultimo_error"] = "No se pudo generar el PDF. No se ha enviado ningún correo a esta persona.";
            Event(person, "ERROR_PDF", actor);
            await SaveDelivery(c, s);
            throw new CartaException(S(person["ultimo_error"]), 503);
        }
        person["estado"] = "ENVIANDO"; person["ultimo_error"] = null;
        Event(person, "INICIO_ENVIO", actor, address);
        await SaveDelivery(c, s); 
        var emailContext = (JsonObject)document.DeepClone();
        emailContext["nombre_titular"] = S(person["nombre"]);
        try { await mail.Send(emailContext, [address], bytes, filename); }
        catch (Exception error)
        {
            person["estado"] = "ERROR_ENVIO";
            person["ultimo_error"] = error is CartaMailException ? error.Message : "El envío no pudo confirmarse. Verifica la recepción antes de reenviar.";
            Event(person, "ERROR_ENVIO", actor);
            await SaveDelivery(c, s);
            throw new CartaException(S(person["ultimo_error"]), 502);
        }
        person["estado"] = "ENVIADO"; person["fecha_envio"] = DateTime.UtcNow.ToString("O"); person["ultimo_error"] = null;
        person["correo_ultimo_envio"] = address;
        Event(person, "ENVIADO", actor, address);
        try { await SaveDelivery(c, s); }
        catch (Exception)
        {
            throw new CartaException("El correo se envió, pero no se pudo registrar. No lo reenvíes sin verificar su recepción.", 500, "ENVIO_POR_VERIFICAR");
        }
    }
    public async Task<object> SendPending(int id, string? actor)
    {
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length];
        await gate.WaitAsync();
        try
        {
            var c = await Find(id); await db.Entry(c).ReloadAsync();
            var snapshot = ReadDelivery(c); EnsureOpen(c, snapshot);
            if (S(snapshot["envios_bloqueados_por_pdf"]) == "true") throw new CartaException("La entrega tiene un PDF firmado vinculado; todos los envíos están bloqueados.", 409);
            var pending = Participants(snapshot).OfType<JsonObject>().Where(p => !Retired(p) && S(p["estado"]) == "SIN_ENVIAR").Select(p => S(p["payroll"])).ToArray();
            var results = new List<object>();
            foreach (var payroll in pending)
            {
                await db.Entry(c).ReloadAsync();
                if (c.estado == "CERRADA") break;
                try { await SendPerson(c, payroll, false, actor); results.Add(new { payroll, success = true, error = (string?)null }); }
                catch (CartaException e)
                {
                    results.Add(new { payroll, success = false, error = e.Message });
     
                    if (e.Code == "ENVIO_POR_VERIFICAR" || db.ChangeTracker.HasChanges()) break;
                }
            }
            await db.Entry(c).ReloadAsync();
            return new { success = true, data = await DtoWithEmails(c), resultados = results };
        }
        finally { gate.Release(); }
    }
    public async Task<cartas_responsiva> SignParticipant(int id, string payroll, string? actor)
    {
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length]; await gate.WaitAsync();
        try
        {
            var c = await Find(id); await db.Entry(c).ReloadAsync();
            var s = ReadDelivery(c); EnsureOpen(c, s); var person = Participant(s, payroll);
            if (Retired(person)) throw new CartaException("La persona fue retirada; no se puede registrar una firma nueva.", 409);
            if (S(person["estado"]) == "FIRMADA") return c;
            if (S(person["estado"]) != "ENVIADO") throw new CartaException("Primero debe confirmarse el envío a esta persona.", 409);
            person["estado"] = "FIRMADA"; person["fecha_firma"] = DateTime.UtcNow.ToString("O");
            Event(person, "FIRMA_REGISTRADA", actor);
            await SaveDelivery(c, s); return c;
        }
        finally { gate.Release(); }
    }

    public static string OwnerNotes(JsonObject snapshot)
    {
        var owner = snapshot["titular"] as JsonObject;
        var name = S(owner?["nombre"]);
        if (name == "") name = S(snapshot["nombre_titular"]);
        var department = S(owner?["department"]);
        return $"Titular del equipo: {(name == "" ? "No registrado" : name)}\nDepartamento: {(department == "" ? "No especificado" : department)}";
    }

    public static JsonObject PdfVersion(cartas_responsiva c, JsonObject snapshot, bool historico)
    {
        var document = (JsonObject)(historico && snapshot["pdf_original"] is JsonObject original ? original : snapshot).DeepClone();
      
        document.Remove("notas_pdf");
        document["version_pdf_cache"] = historico ? "historico" : "vigente";
        if (!historico) document["estado"] = c.estado;
        if (!historico && (Individual(snapshot) || RegisteredCoResponsibilities(c, snapshot).Count > 0))
        {
            document["tipo_carta"] = CurrentType(c, snapshot);

            document["notas_pdf"] = "";
        }
        return document;
    }

    private static bool Retired(JsonObject person) => S(person["estado"]) == "RETIRADO" || S(person["fecha_retiro"]) != "";

    private static JsonArray OriginalCoResponsibilities(cartas_responsiva c, JsonObject s)
    {
        if (s["co_responsables"] is JsonArray array) return (JsonArray)array.DeepClone();
        if (s["co_responsable"] is JsonObject person) return new JsonArray(person.DeepClone());
        return string.IsNullOrEmpty(c.payroll_secundario) ? new() : new JsonArray(new JsonObject { ["payroll"] = c.payroll_secundario, ["nombre"] = c.nombre_secundario });
    }

    private static JsonArray RegisteredCoResponsibilities(cartas_responsiva c, JsonObject s)
    {
        var people = OriginalCoResponsibilities(c, s);
        if (s["participantes_agregados"] is JsonArray added)
            foreach (var person in added.OfType<JsonObject>()) people.Add(person.DeepClone());

        if (s["participantes_reincorporados"] is JsonObject current)
            for (var index = 0; index < people.Count; index++)
                if (people[index] is JsonObject person && current[S(person["payroll"])] is JsonObject replacement)
                    people[index] = replacement.DeepClone();
   
        if (Individual(s))
        {
            foreach (var group in people.OfType<JsonObject>().GroupBy(p => S(p["payroll"])).Where(g => g.Count() > 1).ToArray())
            {
                var payroll = group.Key;
                var matches = Participants(s).OfType<JsonObject>().Where(p => S(p["payroll"]) == payroll).ToArray();
                if (payroll == c.payroll_titular || matches.Length != 1) continue;
                var currentPerson = matches[0];
                if (!int.TryParse(S(currentPerson["ciclo"]), out var cycle) || cycle < 2
                    || currentPerson["ciclos_anteriores"] is not JsonArray archives || archives.Count != cycle - 1
                    || group.Count() > cycle) continue;
                var previous = archives.OfType<JsonObject>().ToArray();
                if (previous.Length != archives.Count || previous.Any(p => S(p["payroll"]) != payroll
                    || S(p["rol"]) != "COMPARTIDO" || S(p["estado"]) != "RETIRADO"
                    || !DateTime.TryParse(S(p["fecha_retiro"]), out _) || S(p["motivo_retiro"]) == ""
                    || p["pdf_snapshot"] is not JsonObject)) continue;
                var names = previous.Select(p => S(p["nombre"])).Append(S(currentPerson["nombre"])).ToHashSet();
                if (group.Any(p => !names.Contains(S(p["nombre"])))) continue;
                var latest = group.LastOrDefault(p => S(p["nombre"]) == S(currentPerson["nombre"]));
                if (latest == null) continue;
                var resolved = latest.DeepClone();
                foreach (var duplicate in group.ToArray()) people.Remove(duplicate);
                people.Add(resolved);
            }
        }
        return people;
    }

    public static string CurrentType(cartas_responsiva c) => CurrentType(c, ReadDelivery(c));
    private static string CurrentType(cartas_responsiva c, JsonObject s) => c.estado == "CERRADA"
        ? c.tipo_carta : ActiveCoResponsibilities(c, s).Count > 0 ? "COMPARTIDA" : "INDIVIDUAL";

    public static JsonArray ActiveCoResponsibilities(cartas_responsiva c, JsonObject s)
    {
        var people = Individual(s) ? Participants(s) : s["participantes_retirados"] as JsonArray ?? new();
        var retired = people.OfType<JsonObject>().Where(Retired).Select(p => S(p["payroll"])).ToHashSet();
        return new JsonArray(RegisteredCoResponsibilities(c, s).OfType<JsonObject>()
            .Where(p => !retired.Contains(S(p["payroll"]))).Select(p => (JsonNode)p.DeepClone()).ToArray());
    }

    public static bool IncludesCurrentPerson(cartas_responsiva c, string payroll) =>
        c.payroll_titular == payroll || ActiveCoResponsibilities(c, ReadDelivery(c)).OfType<JsonObject>().Any(p => S(p["payroll"]) == payroll);

    private static JsonArray LegacyParticipants(cartas_responsiva c, JsonObject s)
    {
        if (c.tipo_carta != "COMPARTIDA" && RegisteredCoResponsibilities(c, s).Count == 0) return new();
        var people = new List<JsonObject> { s["titular"] as JsonObject ?? new JsonObject { ["payroll"] = c.payroll_titular, ["nombre"] = c.nombre_titular } };
        people.AddRange(OriginalCoResponsibilities(c, s).OfType<JsonObject>());
        var retired = s["participantes_retirados"] as JsonArray ?? new();
        return new JsonArray(people.Select((p, index) => {
            var previous = retired.OfType<JsonObject>().FirstOrDefault(r => S(r["payroll"]) == S(p["payroll"]));
            return (JsonNode)(previous?.DeepClone() ?? new JsonObject {
                ["payroll"] = S(p["payroll"]), ["nombre"] = S(p["nombre"]), ["correo"] = S(p["correo"]),
                ["rol"] = index == 0 ? "TITULAR" : "COMPARTIDO", ["estado"] = c.estado,
                ["fecha_envio"] = c.fecha_envio?.ToString("O"), ["fecha_firma"] = c.fecha_firma?.ToString("O"), ["historial"] = s["historial"]?.DeepClone() ?? new JsonArray()
            });
        }).ToArray());
    }

    public async Task<cartas_responsiva> AddParticipant(int id, int payroll, string? actor)
    {
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length];
        await gate.WaitAsync();
        try
        {

            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var c = await Find(id); await db.Entry(c).ReloadAsync();
            if (!Active.Contains(c.estado)) throw new CartaException("La entrega está cerrada; no admite nuevos participantes.", 409);
            var equipment = await db.Equipos.FindAsync(c.service_tag);
            if (equipment == null || equipment.Payroll?.ToString() != c.payroll_titular)
                throw new CartaException("La carta ya no corresponde al titular actual del equipo. Actualiza el inventario.", 409);
            if (new[] { "inactivo", "scrap", "donacion", "donación", "donado", "reciclado", "produccion", "producción", "venta", "ventas" }.Contains(equipment.Estado.Trim().ToLowerInvariant()))
                throw new CartaException("No se pueden agregar participantes a un equipo fuera de servicio.", 409);
            if (await db.cartas_responsivas.CountAsync(x => x.service_tag == c.service_tag && Active.Contains(x.estado)) != 1)
                throw new CartaException("El equipo debe tener una sola entrega activa. Revisa su historial.", 409);
            var employee = await db.Empleados.FindAsync(payroll);
            if (employee == null || !employee.Estado || string.IsNullOrWhiteSpace(employee.Full_Name))
                throw new CartaException("Selecciona un empleado activo con nombre registrado.", 409);
            var s = ReadDelivery(c);
            if (c.payroll_titular == payroll.ToString() || ActiveCoResponsibilities(c, s).OfType<JsonObject>().Any(p => S(p["payroll"]) == payroll.ToString()))
                throw new CartaException("El empleado ya está activo en esta entrega.", 409);
            if (Individual(s) && Participants(s).OfType<JsonObject>().Any(p => S(p["estado"]) == "ENVIANDO"))
                throw new CartaException("Verifica los envíos en curso antes de agregar empleados.", 409);
            var hadIndividualTracking = Individual(s);
            if (!Individual(s))
            {
      
                s = await Snapshot(c);
                if (s["titular"] is not JsonObject)
                    throw new CartaException("La carta anterior no contiene el titular completo. Genera una nueva entrega.", 409);
                var existing = c.tipo_carta == "COMPARTIDA" || RegisteredCoResponsibilities(c, s).Count > 0 ? LegacyParticipants(c, s) : new JsonArray(new JsonObject {
                    ["payroll"] = c.payroll_titular, ["nombre"] = c.nombre_titular,
                    ["correo"] = s["titular"]?["correo"]?.DeepClone(), ["rol"] = "TITULAR", ["estado"] = c.estado,
                    ["fecha_envio"] = c.fecha_envio?.ToString("O"), ["fecha_firma"] = c.fecha_firma?.ToString("O"), ["historial"] = s["historial"]?.DeepClone() ?? new JsonArray()
                });
                s["pdf_original"] = s.DeepClone();
                s["participantes"] = existing;
                s["seguimiento_version"] = 2;
                foreach (var person in existing.OfType<JsonObject>())
                    Event(person, "SEGUIMIENTO_INDIVIDUAL", actor, "Estado previo conservado desde el documento grupal/individual: " + S(person["estado"]));
            }
            else if (s["pdf_original"] is not JsonObject) s["pdf_original"] = s.DeepClone();
            var previous = Participants(s).OfType<JsonObject>().FirstOrDefault(p => S(p["payroll"]) == payroll.ToString());
            var cycles = previous?["ciclos_anteriores"] is JsonArray history ? (JsonArray)history.DeepClone() : new JsonArray();
            if (previous != null)
            {
                if (!Retired(previous)) throw new CartaException("El empleado ya está activo en esta entrega.", 409);
                var archived = (JsonObject)previous.DeepClone();
                archived.Remove("ciclos_anteriores");
                if (!hadIndividualTracking && HasStoredSignedPdf(s))
                    archived["firma_archivo"] = s["firma_archivo"]!.DeepClone();
                if (!hadIndividualTracking && HasLinkedPdf(s))
                    archived["pdf_vinculado"] = s["pdf_vinculado"]!.DeepClone();
                if (!hadIndividualTracking && HasUserPdf(s))
                    archived["pdf_usuario"] = s["pdf_usuario"]!.DeepClone();
                var oldDocument = PdfVersion(c, s, false);
                oldDocument["empleado_pdf"] = RegisteredCoResponsibilities(c, s).OfType<JsonObject>()
                    .First(p => S(p["payroll"]) == payroll.ToString()).DeepClone();
                oldDocument["notas_pdf"] = OwnerNotes(s);
                oldDocument["estado"] = S(previous["estado_anterior_retiro"]);
                ((JsonObject)oldDocument["firmas"]!)["empleado"] = S(previous["nombre"]);
                foreach (var key in new[] { "participantes", "participantes_retirados", "pdf_original" }) oldDocument.Remove(key);
                archived["pdf_snapshot"] = oldDocument;
                archived["nombre_archivo"] = CartaPdf.ParticipantFilename(s, previous);
                cycles.Add(archived);
                Participants(s).Remove(previous);
                if (s["participantes_retirados"] is JsonArray retiredSnapshots)
                    foreach (var retired in retiredSnapshots.OfType<JsonObject>().Where(p => S(p["payroll"]) == payroll.ToString()).ToArray())
                        retiredSnapshots.Remove(retired);
            }
            c.tipo_carta = "COMPARTIDA"; s["tipo_carta"] = "COMPARTIDA";
            if (s["participantes_agregados"] is not JsonArray) s["participantes_agregados"] = new JsonArray();
            if (previous == null) ((JsonArray)s["participantes_agregados"]!).Add(Person(employee));
            else
            {
                if (s["participantes_reincorporados"] is not JsonObject) s["participantes_reincorporados"] = new JsonObject();
                ((JsonObject)s["participantes_reincorporados"]!)[payroll.ToString()] = Person(employee);
            }
            var added = new JsonObject {
                ["payroll"] = payroll.ToString(), ["nombre"] = employee.Full_Name.Trim(), ["correo"] = Null(employee.Correo),
                ["rol"] = "COMPARTIDO", ["estado"] = "SIN_ENVIAR", ["fecha_envio"] = null, ["fecha_firma"] = null,
                ["ultimo_error"] = null, ["historial"] = new JsonArray(), ["fecha_alta"] = DateTime.UtcNow.ToString("O")
            };
            if (previous != null)
            {
                added["ciclo"] = cycles.Count + 1;
                added["ciclos_anteriores"] = cycles;
       
            }
            Event(added, "PARTICIPANTE_AGREGADO", actor, previous == null
                ? "Incorporado al equipo compartido. Pendiente de envío y firma."
                : $"Reincorporado al equipo compartido (participación {cycles.Count + 1}). Nueva carta pendiente de envío y firma; evidencia anterior conservada.");
            Participants(s).Add(added);
            var detail = $"Empleado {payroll} ({employee.Full_Name.Trim()}) agregado a la entrega compartida {id}. Titular sin cambios.";
            db.Movimientos_Equipos.Add(new Movimientos_Equipo {
                Modulo = ModulosHistorial.Cartas,
                Service_Tag = c.service_tag, Hostname = c.hostname, Accion = "PARTICIPANTE_AGREGADO",
                Detalle = detail[..Math.Min(detail.Length, 1000)], Usuario = actor, Fecha = DateTime.UtcNow
            });
            equipment.Trace = detail;
            await SaveDelivery(c, s);
            await transaction.CommitAsync();
            return c;
        }
        finally { gate.Release(); }
    }

    public async Task<cartas_responsiva> RetireParticipant(int id, string payroll, string reason, string? actor)
    {
        reason = reason.Trim();
        if (reason.Length is < 1 or > 500) throw new CartaException("Indica un motivo de retiro de entre 1 y 500 caracteres.");
        var gate = DeliveryLocks[(id & int.MaxValue) % DeliveryLocks.Length]; await gate.WaitAsync();
        try
        {
            var c = await Find(id); await db.Entry(c).ReloadAsync();
            if (c.payroll_titular == payroll) throw new CartaException("El titular solo puede cambiar mediante la reasignación del equipo.", 409);
            var s = ReadDelivery(c);
            var person = Individual(s) ? Participant(s, payroll) : LegacyParticipants(c, s).OfType<JsonObject>().FirstOrDefault(p => S(p["payroll"]) == payroll)
                ?? throw new CartaException("La persona no pertenece a esta entrega.", 404);
            if (S(person["rol"]) == "TITULAR") throw new CartaException("El titular solo puede cambiar mediante reasignación.", 409);
            if (Retired(person)) return c; 
            if (c.estado == "CERRADA") throw new CartaException("La entrega está cerrada.", 409);
            if (S(person["estado"]) == "ENVIANDO") throw new CartaException("Verifica el envío en curso antes de retirar a esta persona.", 409);
            person["estado_anterior_retiro"] = S(person["estado"]);
            person["estado"] = "RETIRADO"; person["fecha_retiro"] = DateTime.UtcNow.ToString("O");
            person["motivo_retiro"] = reason; person["retirado_por"] = actor;
            Event(person, "PARTICIPANTE_RETIRADO", actor, reason);
            var detail = $"Retiro de participante {payroll} ({S(person["nombre"])}) de carta {id}. Motivo: {reason}";
            db.Movimientos_Equipos.Add(new Movimientos_Equipo {
                Modulo = ModulosHistorial.Cartas,
                Service_Tag = c.service_tag, Hostname = c.hostname, Accion = "PARTICIPANTE_RETIRADO",
                Detalle = detail[..Math.Min(detail.Length, 1000)], Usuario = actor, Fecha = DateTime.UtcNow
            });
            if (Individual(s)) await SaveDelivery(c, s);
            else
            {
                if (s["participantes_retirados"] is not JsonArray) s["participantes_retirados"] = new JsonArray();
                ((JsonArray)s["participantes_retirados"]!).Add(person.DeepClone());
                c.tipo_carta = CurrentType(c, s);
                c.datos_json = s.ToJsonString();
                try { await db.SaveChangesAsync(); }
                catch (DbUpdateConcurrencyException) { throw new CartaException("La entrega cambió. Actualiza antes de continuar.", 409); }
            }
            return c;
        }
        finally { gate.Release(); }
    }
}
