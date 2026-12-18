using System.Globalization;
using System.Text;

namespace TRG2._0_VNET.Services;

public sealed record FolderPdf(string Id, string Name, long Size, DateTime ModifiedAt);
public sealed record FolderPdfPage(FolderPdf[] Items, int Total, int Page, int PageSize, DateTime? UpdatedAt, bool Refreshing, string? Error);
public sealed record FolderPdfSelection(string Name, string Folder);


public sealed class CartaFolderBrowser(SignatureFolderMonitor monitor, IConfiguration config,
    IHostApplicationLifetime lifetime, ILogger<CartaFolderBrowser> logger)
{
    private sealed record Entry(FolderPdf Pdf, string Search);
    private readonly object sync = new();
    private Entry[] entries = [];
    private Dictionary<string, Entry> byId = new(StringComparer.Ordinal);
    private string folder = "";
    private bool refreshing;
    private DateTime? updatedAt;
    private DateTime attemptedAt;
    private string? error;

    public FolderPdfPage List(string? query, int page, bool refresh)
    {
        if ((query?.Length ?? 0) > 160 || page < 1) throw new CartaException("La búsqueda o la página no es válida.");
        var root = monitor.Inbox().Folder;
        Entry[] snapshot; DateTime? updated; bool running; string? failure;
        lock (sync)
        {
            if (!string.Equals(folder, root, StringComparison.OrdinalIgnoreCase))
            {
                if (refreshing) return new([], 0, 1, 25, null, true, null);
                folder = root; entries = []; byId = new(StringComparer.Ordinal); updatedAt = null; attemptedAt = default; error = null;
            }
            var now = DateTime.UtcNow;
            var cacheSeconds = Math.Clamp(config.GetValue<int?>("Cartas:Explorador:CacheSeconds") ?? 60, 15, 3600);
            if (!refreshing && (now - attemptedAt).TotalSeconds >= 10
                && (refresh || updatedAt == null || (now - updatedAt.Value).TotalSeconds >= cacheSeconds))
            {
                refreshing = true; attemptedAt = now;
                _ = Task.Run(() => Refresh(root));
            }
            snapshot = entries; updated = updatedAt; running = refreshing; failure = error;
        }
        var terms = Normalize(query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(10).ToArray();
        var filtered = snapshot.Where(e => terms.All(term => e.Search.Contains(term, StringComparison.Ordinal))).ToArray();
        page = Math.Min(page, Math.Max(1, (filtered.Length + 24) / 25));
        return new(filtered.Skip((page - 1) * 25).Take(25).Select(e => e.Pdf).ToArray(), filtered.Length, page, 25, updated, running, failure);
    }

    private void Refresh(string root)
    {
        try
        {
            var maxEntries = Math.Clamp(config.GetValue<int?>("Cartas:Explorador:MaxEntries") ?? 50000, 1000, 200000);
            Dictionary<string, string> oldIds;
            lock (sync) oldIds = entries.ToDictionary(e => e.Pdf.Name, e => e.Pdf.Id, StringComparer.OrdinalIgnoreCase);
            var next = new List<Entry>();
    
            foreach (var info in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                lifetime.ApplicationStopping.ThrowIfCancellationRequested();
                if (!info.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || (info.Attributes & FileAttributes.ReparsePoint) != 0
                    || Guid.TryParseExact(Path.GetFileNameWithoutExtension(info.Name), "N", out _)) continue;
                if (next.Count >= maxEntries) throw new CartaException($"La carpeta supera el límite de {maxEntries:N0} PDF del buscador. Ajusta Cartas:Explorador:MaxEntries en el servidor.", 409);
                var id = oldIds.GetValueOrDefault(info.Name) ?? Guid.NewGuid().ToString("N");
                next.Add(new(new(id, info.Name, info.Length, info.LastWriteTimeUtc), Normalize(info.Name)));
            }
            var sorted = next.OrderBy(e => e.Pdf.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            lock (sync)
            {
                entries = sorted; byId = sorted.ToDictionary(e => e.Pdf.Id, StringComparer.Ordinal);
                updatedAt = DateTime.UtcNow; error = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo actualizar el índice de PDF de la carpeta");
            lock (sync) error = ex is CartaException ce ? ce.Message : "No se pudo actualizar la carpeta. Revisa la ruta y los permisos de lectura de IIS.";
        }
        finally { lock (sync) refreshing = false; }
    }

    public FolderPdfSelection Select(string id)
    {
        var root = monitor.Inbox().Folder;
        lock (sync)
        {
            if (id.Length != 32 || !folder.Equals(root, StringComparison.OrdinalIgnoreCase) || !byId.TryGetValue(id, out var entry))
                throw new CartaException("La selección ya no está disponible. Actualiza la lista y elige el PDF otra vez.", 409);
            return new(entry.Pdf.Name, folder);
        }
    }

    public async Task<FileStream> Open(FolderPdfSelection selection, CancellationToken token)
    {
        var root = monitor.Inbox().Folder;
        if (!root.Equals(selection.Folder, StringComparison.OrdinalIgnoreCase))
            throw new CartaException("El PDF pertenece a otra ruta configurada. Revisa el vínculo con el administrador.", 409);
        var name = selection.Name;
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\') || name.EndsWith(' ') || name.EndsWith('.') || !Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new CartaException("La referencia al PDF no es válida.", 409);
        FileStream? stream = null;
        try
        {
            var path = Path.Combine(root, name);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new CartaException("No se admiten enlaces a archivos fuera de la carpeta.", 409);
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
            if (stream.Length < 10 || stream.Length > monitor.MaxUploadBytes) throw new CartaException("El PDF está vacío o supera el tamaño permitido.", 409);
            var header = new byte[5]; await stream.ReadExactlyAsync(header, token);
            if (Encoding.ASCII.GetString(header) != "%PDF-") throw new CartaException("El archivo seleccionado no es un PDF válido.", 409);
            stream.Position = 0;
            return stream;
        }
        catch (Exception ex)
        {
            if (stream != null) await stream.DisposeAsync();
            if (ex is FileNotFoundException or DirectoryNotFoundException) throw new CartaException("El PDF ya no está en la carpeta. Pudo ser movido, renombrado o eliminado.", 404);
            if (ex is UnauthorizedAccessException or IOException) throw new CartaException("No se puede abrir el PDF. Revisa los permisos de IIS o si el archivo está en uso.", 409);
            throw;
        }
    }

    private static string Normalize(string text) => new string(text.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
}
