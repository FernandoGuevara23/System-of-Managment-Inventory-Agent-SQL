using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace TRG2._0_VNET.Services;

public sealed class ModelosTiposVisibilidadStore
{
    private sealed record StoredVisibility(int Version, int[] ActiveTypeIds);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly string filePath;

    public ModelosTiposVisibilidadStore(IWebHostEnvironment environment, IConfiguration configuration)
    {
        filePath = Path.GetFullPath(configuration["Catalogos:ModelosVisiblesFilePath"]
            ?? Path.Combine(environment.ContentRootPath, "App_Data", "modelos-tipos-visibles.json"));
        var webRoot = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (filePath.Equals(webRoot, StringComparison.OrdinalIgnoreCase)
            || filePath.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La configuración de tipos visibles debe permanecer fuera de wwwroot.");
    }

    public async Task<HashSet<int>> GetActiveTypeIdsAsync(IEnumerable<int> currentEligibleTypeIds, CancellationToken cancellationToken = default)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var stored = await ReadAsync(cancellationToken);
            if (stored is not null) return stored.ActiveTypeIds.Where(id => id > 0).ToHashSet();

            var initial = currentEligibleTypeIds.Where(id => id > 0).Distinct().ToHashSet();
            await WriteAsync(initial, cancellationToken);
            return initial;
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task EnsureInitializedAsync(IEnumerable<int> currentEligibleTypeIds, CancellationToken cancellationToken = default)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            if (await ReadAsync(cancellationToken) is null)
                await WriteAsync(currentEligibleTypeIds.Where(id => id > 0).Distinct(), cancellationToken);
        }
        finally
        {
            writeGate.Release();
        }
    }

    public async Task<HashSet<int>> SetTypeActiveAsync(int typeId, bool active, IEnumerable<int> currentEligibleTypeIds,
        CancellationToken cancellationToken = default)
    {
        if (typeId <= 0) throw new ArgumentOutOfRangeException(nameof(typeId));

        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var stored = await ReadAsync(cancellationToken);
            var activeIds = stored?.ActiveTypeIds.Where(id => id > 0).ToHashSet()
                ?? currentEligibleTypeIds.Where(id => id > 0).Distinct().ToHashSet();
            if (active) activeIds.Add(typeId);
            else activeIds.Remove(typeId);
            await WriteAsync(activeIds, cancellationToken);
            return activeIds;
        }
        finally
        {
            writeGate.Release();
        }
    }

    private async Task<StoredVisibility?> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath)) return null;
        var json = await File.ReadAllTextAsync(filePath, cancellationToken);
        return JsonSerializer.Deserialize<StoredVisibility>(json, JsonOptions)
            ?? throw new InvalidDataException("El archivo de visibilidad de tipos no contiene datos válidos.");
    }

    private async Task WriteAsync(IEnumerable<int> activeTypeIds, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var stored = new StoredVisibility(1, activeTypeIds.Order().ToArray());
            var json = JsonSerializer.Serialize(stored, JsonOptions);
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            await using (var writer = new StreamWriter(stream))
            {
                await writer.WriteAsync(json.AsMemory(), cancellationToken);
                await writer.FlushAsync(cancellationToken);
                stream.Flush(true);
            }
            File.Move(temporaryPath, filePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
