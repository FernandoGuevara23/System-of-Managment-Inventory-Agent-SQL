using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace TRG2._0_VNET.Services;

public sealed class NotificacionesDescartadasStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly string filePath;

    public NotificacionesDescartadasStore(IWebHostEnvironment environment)
    {
        filePath = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "App_Data", "notificaciones-descartadas.json"));
        var webRoot = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (filePath.Equals(webRoot, StringComparison.OrdinalIgnoreCase)
            || filePath.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El archivo de descartes debe permanecer fuera de wwwroot.");
    }

    public async Task<HashSet<string>> GetForUserAsync(int administratorId, CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var users = await ReadAsync(cancellationToken);
            return users.TryGetValue(administratorId, out var dismissed)
                ? new HashSet<string>(dismissed, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task<int> DismissAsync(int administratorId, string notificationId, CancellationToken cancellationToken) =>
        await DismissManyAsync(administratorId, [notificationId], cancellationToken);

    public async Task<int> DismissManyAsync(int administratorId, IEnumerable<string> notificationIds, CancellationToken cancellationToken)
    {
        var requested = notificationIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0) return 0;

        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var users = await ReadAsync(cancellationToken);
            if (!users.TryGetValue(administratorId, out var dismissed))
            {
                dismissed = new HashSet<string>(StringComparer.Ordinal);
                users[administratorId] = dismissed;
            }

            var added = requested.Count(dismissed.Add);
            if (added > 0) await WriteAsync(users, cancellationToken);
            return added;
        }
        finally
        {
            writeGate.Release();
        }
    }

    private async Task<Dictionary<int, HashSet<string>>> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath)) return new Dictionary<int, HashSet<string>>();

        var json = await File.ReadAllTextAsync(filePath, cancellationToken);
        var stored = JsonSerializer.Deserialize<Dictionary<int, List<string>>>(json, JsonOptions)
            ?? throw new InvalidDataException("El archivo de descartes de notificaciones no contiene datos válidos.");
        return stored.ToDictionary(
            entry => entry.Key,
            entry => new HashSet<string>(entry.Value ?? [], StringComparer.Ordinal));
    }

    private async Task WriteAsync(Dictionary<int, HashSet<string>> users, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(users, JsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, filePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
