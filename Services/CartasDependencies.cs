using System.Text.Json.Nodes;

namespace TRG2._0_VNET.Services;

public interface ICartaPdf
{
    bool Available { get; }
    Task<byte[]> Render(JsonObject snapshot);
}

public interface ICartaMail
{
    Task Send(JsonObject snapshot, IReadOnlyCollection<string> recipients, byte[] attachment, string filename);
}

public static class CartaPdf
{
    public static string ParticipantFilename(JsonObject snapshot, JsonObject person)
    {

        var naming = (JsonObject)snapshot.DeepClone();
        naming["payroll_titular"] = CartasService.S(person["payroll"]);
        naming["nombre_titular"] = CartasService.S(person["nombre"]);
        return Filename(naming);
    }

    public static string Filename(JsonObject snapshot)
    {
        var phone = CartasService.Phone(CartasService.S(snapshot["device_type"]));
        var identifier = phone ? CartasService.S(snapshot["numero_telefono"]) : CartasService.S(snapshot["hostname"]);
        if (phone && identifier == "")
        {
            identifier = CartasService.S(snapshot["equipo"]?["numero_telefono"]);
            if (identifier == "")
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    CartasService.S(snapshot["hardware_description"]), @"n[uú]mero de celular:\s*([^\r\n]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success) identifier = match.Groups[1].Value.Trim();
            }
        }
        if (identifier == "") identifier = CartasService.S(snapshot["service_tag"]);
        if (identifier == "") identifier = phone ? "Telefono" : "Hostname";
        var owner = CartasService.S(snapshot["nombre_titular"]); if (owner == "") owner = "Propietario";
        var payroll = CartasService.S(snapshot["payroll_titular"]); if (payroll == "") payroll = "Payroll";
        var name = System.Text.RegularExpressions.Regex.Replace($"{payroll}_{owner}_{identifier}", "[<>:\"/\\\\|?*\\x00-\\x1f]", "_").Trim(' ', '.');
        return (name.Length == 0 ? "carta" : name) + ".pdf";
    }
}
