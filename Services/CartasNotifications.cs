using System.Text.Json.Nodes;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed partial class CartasService
{
    public sealed record Notification(string id, string tipo, string categoria, string titulo, string mensaje, string estado, string url);

    public static IEnumerable<Notification> PendingNotifications(cartas_responsiva c)
    {
        if (c.estado == "CERRADA") yield break;
        var snapshot = ReadDelivery(c);
        var isPhone = Phone(c.device_type);
        var phoneNumber = isPhone ? Pick(snapshot, "numero_telefono", "Numero_Telefono") : "";
        if (isPhone && phoneNumber == "" && snapshot["equipo"] is JsonObject device)
            phoneNumber = Pick(device, "numero_telefono", "Numero_Telefono");
        string identifier;
        if (isPhone)
        {
            var imei = S(snapshot["imei"]).Trim();
            if (imei == "") imei = S(snapshot["equipo"]?["imei"]).Trim();
            identifier = imei == "" ? "IMEI: sin registrar" : $"IMEI: {imei}";
        }
        else
        {
            var hostname = string.IsNullOrWhiteSpace(c.hostname) ? S(snapshot["hostname"]).Trim() : c.hostname.Trim();
            identifier = hostname == "" ? "Hostname: sin registrar" : $"Hostname: {hostname}";
        }
        var phoneDetail = isPhone ? $" · Teléfono: {(phoneNumber == "" ? "sin registrar" : phoneNumber)}" : "";
        var equipment = $"{c.device_type} · {c.service_tag} · {identifier}{phoneDetail}";
   
        var url = $"/cartas-responsivas?carta={c.id}";
        if (Individual(snapshot))
        {
            foreach (var person in Participants(snapshot).OfType<JsonObject>().Where(p => !Retired(p)))
            {
                var state = S(person["estado"]);
                var title = state switch {
                    "SIN_ENVIAR" => "Carta personal sin enviar",
                    "ENVIADO" => "Carta personal pendiente de firma",
                    "ENVIANDO" => "Envío de carta personal por verificar",
                    "ERROR_ENVIO" => "Envío de carta personal no confirmado",
                    _ => null
                };
                if (title == null) continue;
                var payroll = S(person["payroll"]);
                var role = payroll == c.payroll_titular ? "Titular" : "Compartido";
                yield return new Notification($"carta-responsiva-{c.id}-persona-{payroll}", "carta_responsiva", "Cartas responsivas", title,
                    $"{S(person["nombre"])} · Payroll: {payroll} · {role} · Titular: {c.nombre_titular} · {equipment}", state, url);
            }
        }
        else if (c.estado is "SIN_ENVIAR" or "ENVIADO")
        {
            var shared = ActiveCoResponsibilities(c, snapshot).OfType<JsonObject>().Select(p => S(p["nombre"])).ToArray();
            var group = shared.Length > 0 ? $" · Compartidos: {string.Join(", ", shared)} · Seguimiento grupal" : "";
            yield return new Notification($"carta-responsiva-{c.id}", "carta_responsiva", "Cartas responsivas",
                c.estado == "SIN_ENVIAR" ? "Carta responsiva sin enviar" : "Carta pendiente de firma",
                $"Titular: {c.nombre_titular}{group} · {equipment}", c.estado, url);
        }
    }
}
