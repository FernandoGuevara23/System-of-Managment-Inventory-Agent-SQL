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
}
