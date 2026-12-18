using System.Security.Cryptography;
using System.Text;

namespace TRG2._0_VNET.Services;

public sealed class SignedCartaFiles(IConfiguration config, IHostEnvironment environment, RuntimeApplicationSettings runtimeSettings)
{
    private string Root()
    {
        var source = runtimeSettings.GetSignatureFolder();
        var useConfiguredInbox = config.GetValue<bool>("Cartas:FirmasArchivo:SeleccionManual")
            && !config.GetValue<bool>("Cartas:FirmasArchivo:Enabled")
            && !string.IsNullOrWhiteSpace(source);
        var root = Path.GetFullPath(useConfiguredInbox
            ? source!
            : config["Cartas:FirmasArchivo:StorageFolder"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "CartasFirmadas"));
        var web = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "wwwroot"));
        var sameAsInbox = !string.IsNullOrWhiteSpace(source)
            && root.TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        if (root.Equals(web, StringComparison.OrdinalIgnoreCase) || root.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new CartaException("El archivo permanente de firmas debe estar fuera de wwwroot.", 409);
        if (sameAsInbox && (!config.GetValue<bool>("Cartas:FirmasArchivo:SeleccionManual")
            || config.GetValue<bool>("Cartas:FirmasArchivo:Enabled")))
            throw new CartaException("La carpeta permanente solo puede compartir la UNC de entrada con la selección manual y el escáner desactivado.", 409);
        return root;
    }
    public async Task<string> Store(string source, string expectedHash, CancellationToken token)
    {
        var root = Root(); Directory.CreateDirectory(root);
        var id = Guid.NewGuid().ToString("N") + ".pdf";
        var destination = Path.Combine(root, id); var temp = destination + ".tmp";
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None, 81920, true))
            {
                var max = Math.Clamp(config.GetValue<int?>("Cartas:FirmasArchivo:MaxPdfMegabytes") ?? 25, 1, 250) * 1024L * 1024;
                if (input.Length > max || input.Length < 10) throw new CartaException("El PDF cambió de tamaño o está incompleto.", 409);
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
                await input.CopyToAsync(output, token); await output.FlushAsync(token);
                output.Position = 0;
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(output, token));
                if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) throw new CartaException("El PDF cambió durante la copia; no se registró la firma.", 409);
                output.Flush(true);
            }
            File.Move(temp, destination); 
            return id;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public async Task<byte[]> Read(string id, string expectedHash, CancellationToken token)
    {
        if (!id.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(id[..^4], "N", out _))
            throw new CartaException("La referencia al PDF firmado no es válida.", 409);
        var path = Path.Combine(Root(), id);
        if (!File.Exists(path)) throw new CartaException("No se encuentra la copia del PDF firmado. Revisa el archivo permanente o restaura su respaldo.", 409);
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new CartaException("El PDF firmado guardado no coincide con su huella registrada. No se mostrará un documento diferente.", 409);
        return bytes;
    }

}
