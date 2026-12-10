using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using TRG2._0_VNET.Models;

namespace TRG2._0_VNET.Services;

public sealed class AvisosEventosStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly string filePath;

    public AvisosEventosStore(IWebHostEnvironment environment)
    {
        filePath = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "App_Data", "avisos-eventos.json"));
        var webRoot = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (filePath.Equals(webRoot, StringComparison.OrdinalIgnoreCase)
            || filePath.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El archivo de avisos debe permanecer fuera de wwwroot.");
    }

    public async Task<IReadOnlyList<AvisoEvento>> GetAllAsync(CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken);
        try { return await ReadAsync(cancellationToken); }
        finally { writeGate.Release(); }
    }

    public async Task<AvisoEvento> CreateAsync(AvisoEventoRequest request, string autor, CancellationToken cancellationToken)
    {
        var (nombre, descripcion) = Validate(request);
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var avisos = await ReadAsync(cancellationToken);
            var ahora = DateTimeOffset.Now;
            var fecha = DateOnly.FromDateTime(ahora.DateTime);
            var aviso = new AvisoEvento(Guid.NewGuid(), nombre, descripcion, fecha, autor, true, ahora, ahora);
            await WriteAsync([aviso, .. avisos], cancellationToken);
            return aviso;
        }
        finally { writeGate.Release(); }
    }

    public async Task<AvisoEvento?> UpdateAsync(Guid id, AvisoEventoRequest request, CancellationToken cancellationToken)
    {
        var (nombre, descripcion) = Validate(request);
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var avisos = await ReadAsync(cancellationToken);
            var index = avisos.FindIndex(aviso => aviso.Id == id);
            if (index < 0) return null;
            var current = avisos[index];
            var updated = current with { Nombre = nombre, Descripcion = descripcion, ActualizadoEn = DateTimeOffset.UtcNow };
            avisos[index] = updated;
            await WriteAsync(avisos, cancellationToken);
            return updated;
        }
        finally { writeGate.Release(); }
    }

    public async Task<AvisoEvento?> SetActiveAsync(Guid id, bool activo, CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var avisos = await ReadAsync(cancellationToken);
            var index = avisos.FindIndex(aviso => aviso.Id == id);
            if (index < 0) return null;
            var updated = avisos[index] with { Activo = activo, ActualizadoEn = DateTimeOffset.UtcNow };
            avisos[index] = updated;
            await WriteAsync(avisos, cancellationToken);
            return updated;
        }
        finally { writeGate.Release(); }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            var avisos = await ReadAsync(cancellationToken);
            var restantes = avisos.Where(aviso => aviso.Id != id).ToList();
            if (restantes.Count == avisos.Count) return false;
            await WriteAsync(restantes, cancellationToken);
            return true;
        }
        finally { writeGate.Release(); }
    }

    private async Task<List<AvisoEvento>> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath)) return [];
        var json = await File.ReadAllTextAsync(filePath, cancellationToken);
        return JsonSerializer.Deserialize<List<AvisoEvento>>(json, JsonOptions)
            ?? throw new InvalidDataException("El archivo de avisos de eventos no contiene datos válidos.");
    }

    private async Task WriteAsync(List<AvisoEvento> avisos, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(avisos, JsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, filePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static (string Nombre, string Descripcion) Validate(AvisoEventoRequest request)
    {
        var nombre = request.Nombre?.Trim() ?? "";
        var descripcion = request.Descripcion?.Trim() ?? "";
        if (nombre.Length is < 1 or > 120) throw new ArgumentException("El nombre debe tener entre 1 y 120 caracteres.");
        if (descripcion.Length is < 1 or > 2000) throw new ArgumentException("La descripción debe tener entre 1 y 2000 caracteres.");
        return (nombre, descripcion);
    }
}
