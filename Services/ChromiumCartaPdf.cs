using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json.Nodes;
namespace TRG2._0_VNET.Services;

public sealed class ChromiumCartaPdf(IConfiguration configuration) : ICartaPdf, IDisposable
{

    private readonly long cacheLimit = Math.Clamp(configuration.GetValue<int?>("Cartas:PdfCache:MaxMegabytes") ?? 64, 1, 512) * 1024L * 1024;
    private readonly TimeSpan cacheLifetime = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue<int?>("Cartas:PdfCache:Minutes") ?? 30, 1, 1440));
    private readonly bool cacheEnabled = configuration.GetValue<bool?>("Cartas:PdfCache:Enabled") ?? true;
    private readonly MemoryCache cache = new(new MemoryCacheOptions {
        SizeLimit = Math.Clamp(configuration.GetValue<int?>("Cartas:PdfCache:MaxMegabytes") ?? 64, 1, 512) * 1024L * 1024
    });
    private readonly SemaphoreSlim[] renderLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public void Dispose() => cache.Dispose();

    private string? Browser
    {
        get
        {
            var configured = configuration["Cartas:BrowserPath"];
            if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
            var candidates = new List<string> { @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "/usr/bin/microsoft-edge", "/usr/bin/google-chrome", "/usr/bin/chromium" };
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) foreach (var name in new[] { "msedge.exe", "msedge", "microsoft-edge", "google-chrome", "chromium" }) candidates.Add(Path.Combine(folder, name));
            return candidates.FirstOrDefault(File.Exists);
        }
    }
    public bool Available => Browser != null;
    public string Html(JsonObject s)
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cartas", "FO-ITS-005_IT_Asset_Agreement_R04_Nuevo_v12.html"));
        var person = s["empleado_pdf"] as JsonObject ?? s["titular"] as JsonObject ?? new(); var signatures = s["firmas"] as JsonObject ?? new();
        var equipment = s["equipo"] as JsonObject ?? new();
        var people = (s["co_responsables"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var hardware = CartasService.Pick(s, "hardware_description");
        var deviceType = CartasService.Pick(s, "device_type") is { Length: > 0 } type ? type : CartasService.S(equipment["device_type"]);
        var isPhone = CartasService.Phone(deviceType);
        var employeeNumber = CartasService.S(person["payroll"]);
        var brandModel = CartasService.Pick(s, "brand_model") is { Length: > 0 } brand ? brand : $"{CartasService.S(s["marca"])} {CartasService.S(s["modelo"])}".Trim();
        var mac = CartasService.Pick(s, "mac") is { Length: > 0 } macAddress ? macAddress : CartasService.Pick(equipment, "mac");
        if (mac == "") mac = HardwareValue(hardware, "MAC");
        var imei = CartasService.Pick(s, "imei") is { Length: > 0 } deviceImei ? deviceImei : CartasService.Pick(equipment, "imei");
        var phoneNumber = CartasService.Pick(s, "numero_telefono") is { Length: > 0 } number ? number : CartasService.Pick(equipment, "numero_telefono");
        if (phoneNumber == "") phoneNumber = HardwareValue(hardware, "Numero de celular");
        var map = new Dictionary<string, string> {
            ["full_name"] = CartasService.Pick(person, "nombre") is { Length: > 0 } personName ? personName : CartasService.Pick(s, "nombre_titular"),
            ["employee_number"] = employeeNumber.Length > 0 ? employeeNumber : CartasService.Pick(s, "payroll_titular"),
            ["position"] = CartasService.Pick(person, "position") is { Length: > 0 } position ? position : CartasService.S(s["position"]),
            ["department"] = CartasService.Pick(person, "department") is { Length: > 0 } department ? department : CartasService.S(s["department"]),
            ["brand_model"] = brandModel,
            ["hardware_description"] = deviceType,
            ["accessories"] = CartasService.Pick(s, "accesorios") is { Length: > 0 } accessories ? accessories : CartasService.S(equipment["accesorios"]),
            ["serial_number"] = CartasService.Pick(s, "service_tag") is { Length: > 0 } serviceTag ? serviceTag : CartasService.S(equipment["service_tag"]),
            ["mac_imei"] = isPhone ? imei : mac,
            ["hostname"] = isPhone ? "" : CartasService.Pick(s, "hostname") is { Length: > 0 } hostname ? hostname : CartasService.S(equipment["hostname"]),
            ["cell_phone_number"] = isPhone ? phoneNumber : "",
            ["notes"] = s.ContainsKey("notas_pdf") ? CartasService.S(s["notas_pdf"]) : CartasService.S(s["formato_participante_version"]) == "3" ? "" : CartasService.S(s["formato_participante_version"]) == "2" ? CartasService.OwnerNotes(s) : people.Length > 0 ? CartasService.Notes(people) : CartasService.Pick(s, "notas", "observaciones"),
            ["assignment_date"] = CartasService.S(s["fecha_asignacion"]) is { Length: > 0 } date ? date : "Not recorded"
        };
        html = Regex.Replace(html, @"\{\{\s*(.*?)\s*\}\}", m => {
            var expression = m.Groups[1].Value;
            var match = Regex.Match(expression, @"^firmas\.get\('([^']+)', ''\)$");
            var value = match.Success ? CartasService.S(signatures[match.Groups[1].Value]) : map.GetValueOrDefault(expression.Split(" or ")[0], "");
            return WebUtility.HtmlEncode(value);
        });
        return html;
    }

    private static string HardwareValue(string hardware, string label)
    {
        var match = Regex.Match(hardware, $@"(?:^|\r?\n)\s*{Regex.Escape(label)}:\s*([^\r\n]+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : "";
    }
    public async Task<byte[]> Render(JsonObject snapshot)
    {
     
        var html = Html(snapshot);
        if (!cacheEnabled) return await RenderHtml(html);
        var identity = new JsonObject {
            ["html"] = html, ["estado"] = CartasService.S(snapshot["estado"]),
            ["tipo"] = CartasService.S(snapshot["tipo_carta"]),
            ["version"] = CartasService.S(snapshot["version_pdf_cache"]),
            ["firmante"] = CartasService.S(snapshot["payroll_firmante_cache"])
        }.ToJsonString();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        var key = Convert.ToHexString(hash);
        if (cache.TryGetValue<byte[]>(key, out var cached) && cached != null) return cached.ToArray();
        var gate = renderLocks[hash[0] % renderLocks.Length];
        await gate.WaitAsync();
        try
        {
          
            if (cache.TryGetValue<byte[]>(key, out cached) && cached != null) return cached.ToArray();
            var bytes = await RenderHtml(html);
            if (bytes.LongLength <= cacheLimit)
                cache.Set(key, bytes, new MemoryCacheEntryOptions {
                    Size = bytes.LongLength, AbsoluteExpirationRelativeToNow = cacheLifetime
                });
            return bytes.ToArray();
        }
        finally { gate.Release(); }
    }

    private async Task<byte[]> RenderHtml(string html)
    {
        var browser = Browser ?? throw new InvalidOperationException("No se encontró Edge o Chromium para generar el PDF.");
        var directory = Path.Combine(Path.GetTempPath(), "inventario-carta-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "carta.html"); var output = Path.Combine(directory, "carta.pdf");
            await File.WriteAllTextAsync(input, html);
            var start = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "--headless", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer", "--user-data-dir=" + Path.Combine(directory, "profile"), "--print-to-pdf=" + output, new Uri(input).AbsoluteUri }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el generador PDF.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(true); await process.WaitForExitAsync(); throw new TimeoutException("El generador PDF excedió 60 segundos."); }
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0 || !File.Exists(output)) throw new InvalidOperationException("El navegador no generó el PDF de la plantilla.");
            var bytes = await File.ReadAllBytesAsync(output);
            if (bytes.Length < 5 || Encoding.ASCII.GetString(bytes, 0, 5) != "%PDF-")
                throw new InvalidOperationException("El generador no devolvió un documento PDF válido.");
            return bytes;
        }
        finally
        {
            
            var full = Path.GetFullPath(directory); var root = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(full).StartsWith("inventario-carta-", StringComparison.Ordinal))
                try { Directory.Delete(full, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
