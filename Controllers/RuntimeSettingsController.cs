using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security;
using TRG2._0_VNET.Services;

namespace TRG2._0_VNET.Controllers;

[ApiController]
[Authorize]
[Route("api/configuracion/sistema")]
public sealed class RuntimeSettingsController(RuntimeApplicationSettings settings, IConfiguration configuration,
    IHostEnvironment environment, ILogger<RuntimeSettingsController> logger) : ControllerBase
{
    public sealed record FolderEntry(string Path, string Name);
    public sealed record FolderBrowser(string[] Roots, string Root, string Current, string? Parent, FolderEntry[] Folders);

    private bool ExposePasswordForTesting => environment.IsProduction()
        && configuration.GetValue<bool>("RuntimeSettings:ExposeSmtpPasswordForTesting");

    [HttpGet]
    public IActionResult Get() => Ok(new { success = true, data = settings.GetView(ExposePasswordForTesting) });

    [HttpGet("carpetas")]
    public IActionResult BrowseFolders([FromQuery] string? path)
    {
        try
        {
            var roots = new[] { settings.GetSignatureFolder(), configuration["Cartas:FirmasArchivo:Folder"] }
                .Where(value => !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value))
                .Select(value => Path.GetPathRoot(Path.GetFullPath(value!.Trim())))
                .Where(root => !string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (roots.Length == 0) return BadRequest(new { success = false, error = "No hay una unidad o recurso compartido disponible para explorar." });

            var requestedPath = string.IsNullOrWhiteSpace(path) ? roots[0]! : Path.GetFullPath(path.Trim());
            var root = roots.FirstOrDefault(candidate => IsWithinRoot(candidate!, requestedPath));
            if (root is null) return BadRequest(new { success = false, error = "La ruta solicitada está fuera de las unidades configuradas." });
            EnsureNoReparsePoints(root, requestedPath);
            if (!Directory.Exists(requestedPath)) return BadRequest(new { success = false, error = "La carpeta no existe o no está disponible." });

            var folders = Directory.EnumerateDirectories(requestedPath, "*", SearchOption.TopDirectoryOnly)
                .Where(folder => (System.IO.File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                .OrderBy(folder => Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase)
                .Select(folder => new FolderEntry(Path.GetFullPath(folder), Path.GetFileName(folder))).ToArray();
            var parent = requestedPath.Equals(root, StringComparison.OrdinalIgnoreCase) ? null : Directory.GetParent(requestedPath)?.FullName;
            return Ok(new { success = true, data = new FolderBrowser(roots!, root, requestedPath, parent, folders) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            logger.LogWarning(ex, "No se pudo explorar la ruta de carpetas solicitada.");
            return BadRequest(new { success = false, error = "No se pudo leer la carpeta. Verifica que exista y que el servidor tenga permisos." });
        }
    }

    private static bool IsWithinRoot(string root, string path)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureNoReparsePoints(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var current = root;
        if (relative == ".") return;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..") throw new ArgumentException("La ruta no es válida.");
            current = Path.Combine(current, segment);
            if ((System.IO.File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("No se permite navegar por carpetas enlazadas.");
        }
    }

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] RuntimeSettingsUpdate request, CancellationToken token)
    {
        try
        {
            var view = await settings.SaveAsync(request, token);
            if (ExposePasswordForTesting) view = settings.GetView(includePasswordForTesting: true);
            return Ok(new { success = true, data = view, message = "Configuración guardada correctamente." });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            logger.LogError(ex, "No se pudo guardar la configuración runtime.");
            return StatusCode(500, new { success = false, error = "No se pudo guardar la configuración en el servidor." });
        }
    }

    [HttpPut("carpeta")]
    [HttpPost("carpeta")]
    public async Task<IActionResult> SaveSignatureFolder([FromBody] SaveSignatureFolderRequest request, CancellationToken token)
    {
        try
        {
            var view = await settings.SaveSignatureFolderAsync(request.SignatureFolder, token);
            return Ok(new { success = true, data = new { signatureFolder = view.SignatureFolder }, message = "Carpeta de firmas guardada correctamente." });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            logger.LogError(ex, "No se pudo guardar la carpeta de firmas.");
            return StatusCode(500, new { success = false, error = "No se pudo guardar la carpeta de firmas en el servidor." });
        }
    }

    public sealed record SaveSignatureFolderRequest(string SignatureFolder);
}
