using System.Globalization;
using System.Text;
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
    Task SendReminder(JsonObject snapshot, string recipient, string letterName);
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
        var deviceType = CartasService.S(snapshot["device_type"]);
        var phone = CartasService.Phone(deviceType);
        var hostname = CartasService.S(snapshot["hostname"]);
        var identifier = phone ? deviceType : UsesHostname(deviceType) ? hostname : deviceType;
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
        if (identifier == "") identifier = CartasService.S(snapshot["device_type"]);
        if (identifier == "") identifier = phone ? "Telefono" : "Hostname";
        var owner = CartasService.S(snapshot["nombre_titular"]); if (owner == "") owner = "Propietario";
        var payroll = CartasService.S(snapshot["payroll_titular"]); if (payroll == "") payroll = "Payroll";
        var name = System.Text.RegularExpressions.Regex.Replace($"{payroll}_{owner}_{identifier}", "[<>:\"/\\\\|?*\\x00-\\x1f]", "_").Trim(' ', '.');
        return (name.Length == 0 ? "carta" : name) + ".pdf";
    }           

    private static bool UsesHostname(string deviceType)
    {
        var normalized = new string(deviceType.Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray()).ToUpperInvariant();
        return System.Text.RegularExpressions.Regex.IsMatch(
            normalized,
            @"\b(?:LAPTOP|NOTEBOOK|DESKTOP|WORKSTATION|COMPUTER|COMPUTADORA|ORDENADOR|PORTATIL|PC|ALL[ -]?IN[ -]?ONE)\b");
    }
}
