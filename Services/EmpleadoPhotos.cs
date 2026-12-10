namespace TRG2._0_VNET.Services;

public sealed class EmpleadoPhotos(IWebHostEnvironment environment, IConfiguration config)
{
    public const long MaxFileBytes = 5 * 1024 * 1024;
    private string Resolve(string path) => Path.GetFullPath(path, environment.ContentRootPath);
    private string Folder => Resolve(config["Empleados:PhotoFolder"] ?? "uploads/empleados");
    private static bool IsName(string name) => !string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name)
        && name.IndexOfAny(['/', '\\', ':']) < 0 && name is not "." and not "..";
    public static bool Allowed(string filename) => Path.GetExtension(filename).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png";

    public async Task<string?> SaveAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || string.IsNullOrEmpty(file.FileName)) return null;
        if (!Allowed(file.FileName)) throw new EmpleadoValidationException("La foto debe ser JPG, JPEG o PNG");
        if (file.Length is <= 0 or > MaxFileBytes) throw new EmpleadoValidationException("La foto no debe superar 5 MB.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var expectedContentType = extension == ".png" ? "image/png" : "image/jpeg";
        if (!string.IsNullOrWhiteSpace(file.ContentType) && !file.ContentType.Equals(expectedContentType, StringComparison.OrdinalIgnoreCase))
            throw new EmpleadoValidationException("El contenido de la foto no coincide con su formato.");

        await using (var input = file.OpenReadStream())
        {
            var header = new byte[8];
            var bytesRead = await input.ReadAsync(header, ct);
            var isPng = bytesRead >= 8 && header.AsSpan().SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var isJpeg = bytesRead >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
            if (extension == ".png" ? !isPng : !isJpeg)
                throw new EmpleadoValidationException("El archivo no contiene una imagen PNG o JPG válida.");
        }

        var name = Guid.NewGuid().ToString("N") + extension;
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        try
        {
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await file.CopyToAsync(output, ct);
        }
        catch { File.Delete(path); throw; }
        return "/api/empleados/fotos/" + name;
    }

    public void RemoveNew(string? url)
    {
        if (url is null) return;
        var name = url.Split('/').Last();
        if (IsName(name)) File.Delete(Path.Combine(Folder, name));
    }

    public string? Find(string name)
    {
        if (!IsName(name) || !Allowed(name)) return null;
        var path = Path.Combine(Folder, name);
        if (File.Exists(path)) return path;
        var legacy = config["Empleados:LegacyPhotoFolder"];
        if (string.IsNullOrWhiteSpace(legacy)) return null;
        path = Path.Combine(Resolve(legacy), name);
        return File.Exists(path) ? path : null;
    }
}
