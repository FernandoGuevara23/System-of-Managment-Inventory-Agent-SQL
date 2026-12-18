using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed partial class CartasService
{
    private static string ValidCurrentEmail(Empleado? employee, string payroll)
    {
        if (employee == null || !employee.Estado)
            throw new CartaException($"El empleado {payroll} no existe o está inactivo. No se enviará al correo anterior.", 409);
        var address = employee.Correo?.Trim() ?? "";
        if (!Regex.IsMatch(address, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
            throw new CartaException($"El empleado {payroll} no tiene un correo actual válido. Corrígelo en Empleados antes de enviar.", 409);
        return address;
    }

    private static JsonArray DeliveryRecipients(cartas_responsiva c, JsonObject s)
    {
        var people = ActiveCoResponsibilities(c, s);
        people.Insert(0, new JsonObject { ["payroll"] = c.payroll_titular, ["nombre"] = c.nombre_titular });
        return people;
    }


    public async Task<object> DtoWithEmails(cartas_responsiva c)
    {
        var dto = (Dictionary<string, object?>)Dto(c);
        var s = ReadDelivery(c);
        var recipients = DeliveryRecipients(c, s);
        foreach (var recipient in recipients.OfType<JsonObject>())
            recipient["nombre_archivo"] = CartaPdf.Filename(s);
        var participants = (JsonArray)dto["participantes"]!;
        var ids = recipients.Concat(participants).OfType<JsonObject>()
            .Select(p => int.TryParse(S(p["payroll"]), out var n) ? (int?)n : null)
            .Where(n => n.HasValue).Select(n => n!.Value).Distinct().ToArray();
        var employees = await db.Empleados.AsNoTracking().Where(e => ids.Contains(e.Payroll)).ToDictionaryAsync(e => e.Payroll);
        foreach (var person in recipients.Concat(participants).OfType<JsonObject>())
        {
            var payroll = S(person["payroll"]);
            var employee = int.TryParse(payroll, out var n) ? employees.GetValueOrDefault(n) : null;
            person["correo_actual"] = Null(employee?.Correo);
            person["empleado_activo"] = employee?.Estado == true;
            person["Foto_URL"] = Null(employee?.Foto_URL);
            var sent = (person["historial"] as JsonArray)?.OfType<JsonObject>()
                .LastOrDefault(e => S(e["accion"]) == "ENVIADO");
            var last = S(person["correo_ultimo_envio"]);
            if (last == "" && sent != null) last = S(sent["detalle"]);
            var currentPerson = participants.OfType<JsonObject>().FirstOrDefault(p => S(p["payroll"]) == payroll);
            var reentry = int.TryParse(S(currentPerson?["ciclo"]), out var cycle) && cycle > 1;
            if (last == "" && !reentry && s["historial_envios"] is JsonArray sends)
                last = sends.OfType<JsonObject>().SelectMany(e => (e["destinatarios"] as JsonArray ?? new()).OfType<JsonObject>())
                    .LastOrDefault(e => S(e["payroll"]) == payroll)?["correo"]?.ToString() ?? "";
            person["correo_ultimo_envio"] = Null(last);
        }
        dto["destinatarios_correo"] = recipients;
        return dto;
    }

    public async Task<cartas_responsiva> SendSignatureReminder(int id, string payroll)
    {
        var card = await Find(id);
        var snapshot = ReadDelivery(card);
        JsonObject recipient;
        if (Individual(snapshot))
        {
            EnsureOpen(card, snapshot);
            recipient = Participant(snapshot, payroll);
            if (Retired(recipient)) throw new CartaException("La persona fue retirada de esta entrega y no puede recibir recordatorios.", 409);
            if (S(recipient["estado"]) == "FIRMADA") throw new CartaException("La carta de esta persona ya está firmada.", 409);
            if (S(recipient["estado"]) != "ENVIADO") throw new CartaException("Primero debe enviarse la carta a esta persona para poder recordarle la firma.", 409);
        }
        else
        {
            if (card.estado == "CERRADA") throw new CartaException("La entrega está cerrada.", 409);
            if (card.estado == "FIRMADA") throw new CartaException("La carta ya está firmada.", 409);
            if (card.estado != "ENVIADO") throw new CartaException("Primero debe enviarse la carta para poder recordar la firma.", 409);
            recipient = DeliveryRecipients(card, snapshot).OfType<JsonObject>()
                .FirstOrDefault(person => S(person["payroll"]) == payroll)
                ?? throw new CartaException("El empleado no pertenece a esta carta.", 404);
        }

        if (S(snapshot["envios_bloqueados_por_pdf"]) == "true")
            throw new CartaException("La entrega tiene un PDF firmado vinculado; no se enviarán recordatorios.", 409);

        var employee = int.TryParse(payroll, out var number)
            ? await db.Empleados.AsNoTracking().FirstOrDefaultAsync(person => person.Payroll == number) : null;
        var address = ValidCurrentEmail(employee, payroll);
        var emailContext = (JsonObject)snapshot.DeepClone();
        emailContext["nombre_titular"] = S(recipient["nombre"]);
        var filename = Individual(snapshot)
            ? CartaPdf.ParticipantFilename(snapshot, recipient)
            : CartaPdf.Filename(snapshot);
        var letterName = Path.GetFileNameWithoutExtension(filename);

        try { await mail.SendReminder(emailContext, address, letterName); }
        catch (Exception error)
        {
            throw new CartaException(error is CartaMailException ? error.Message : "No se pudo enviar el recordatorio de firma.", 502);
        }
        return card;
    }
}
