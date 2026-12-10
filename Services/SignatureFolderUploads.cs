using System.Text.Json;

namespace TRG2._0_VNET.Services;

public sealed partial class SignatureFolderMonitor
{
    public sealed record SignatureInbox(string Folder, bool Enabled, long MaxFileBytes);
    public sealed record FolderConnection(bool Connected, string Folder, string Message);
    public sealed record DestinationFolder(string RelativePath, string Name);
    public sealed record DestinationOptions(string Root, string Current, string? Parent, bool Enabled, long MaxFileBytes, DestinationFolder[] Folders);
    public long MaxUploadBytes => Math.Clamp(config.GetValue<int?>("Cartas:FirmasArchivo:MaxPdfMegabytes") ?? 25, 1, 250) * 1024L * 1024;
    public SignatureInbox Inbox() => new(InputFolder(), Enabled, MaxUploadBytes);

    public DestinationOptions Destinations(string? relativePath)
    {
        var root = InputFolder();
        var current = ResolveDestinationFolder(relativePath);
        var currentRelative = current.Equals(root, StringComparison.OrdinalIgnoreCase) ? "" : Path.GetRelativePath(root, current);
        var parent = currentRelative.Length == 0 ? null : Path.GetDirectoryName(currentRelative) ?? "";
        if (parent == ".") parent = "";
        var folders = new List<DestinationFolder>();
        foreach (var directory in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            folders.Add(new(Path.GetRelativePath(root, directory), Path.GetFileName(directory)));
        }
        return new(root, currentRelative, parent, Enabled, MaxUploadBytes, folders.ToArray());
    }

    public string ResolveDestinationFolder(string? relativePath)
    {
        var root = InputFolder();
        if (string.IsNullOrWhiteSpace(relativePath)) return RequireExistingDestination(root);
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        var segments = relativePath.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(relativePath) || segments.Length == 0 || segments.Any(segment => segment is "." or ".."
            || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new CartaException("La carpeta destino seleccionada no es válida.", 400);
        var destination = root;
        foreach (var segment in segments)
        {
            destination = Path.GetFullPath(Path.Combine(destination, segment));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new CartaException("La carpeta destino debe estar dentro de la ruta configurada.", 400);
            destination = RequireExistingDestination(destination);
        }
        return destination;
    }

    private static string RequireExistingDestination(string folder)
    {
        if (!Directory.Exists(folder)) throw new CartaException("La carpeta destino ya no está disponible. Actualiza la lista y vuelve a elegir.", 409);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new CartaException("No se permiten carpetas enlazadas como destino.", 400);
        return folder;
    }

    public FolderConnection CheckFolderConnection()
    {
        var folder = InputFolder();
        if (!Directory.Exists(folder))
            return new(false, folder, "La carpeta no existe o no está disponible para el proceso del servidor.");

        string? probe = null;
        try
        {
            _ = Directory.EnumerateFileSystemEntries(folder).Take(1).ToArray();
            probe = Path.Combine(folder, ".trg2-conexion-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                stream.WriteByte(1);
                stream.Flush(true);
                stream.Position = 0;
                if (stream.ReadByte() != 1) throw new IOException("No se pudo verificar la lectura del archivo de prueba.");
            }
            File.Delete(probe);
            probe = null;
            return new(true, folder, "Conexión confirmada: el servidor puede leer y escribir en la carpeta.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            logger.LogWarning(e, "No se pudo comprobar lectura y escritura en la carpeta de firmas {Folder}", folder);
            return new(false, folder, $"No se pudo leer o escribir en la carpeta desde el servidor. Revisa la conexión y los permisos de IIS. Detalle: {e.Message}");
        }
        finally
        {
            if (probe is not null)
            {
                try { File.Delete(probe); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { logger.LogWarning(e, "No se pudo eliminar el archivo temporal de prueba {Probe}", probe); }
            }
        }
    }

    private string InputFolder()
    {
        var configured = runtimeSettings.GetSignatureFolder();
        if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured))
            throw new CartaException("Configura una ruta absoluta o UNC en Cartas:FirmasArchivo:Folder.", 409);
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        var web = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (folder.Equals(web, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new CartaException("La carpeta de firmas debe estar fuera de wwwroot.", 409);
        return folder;
    }
    public async Task<T> StoreForCard<T>(IFormFile file, string actor, string? relativeFolder, CancellationToken token,
        Func<string, string, Stream, CancellationToken, Task<T>> associate)
    {
        if (!Enabled) throw new CartaException("La revisión de firmas está desactivada en el servidor.", 409);
        if (string.IsNullOrWhiteSpace(actor)) throw new CartaException("Inicia sesión para subir la carta firmada.", 401);
        var name = file.FileName;
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\') || name.EndsWith(' ') || name.Length > 240
            || !Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new CartaException("Selecciona un PDF con un nombre de archivo válido.");
        if (file.Length < 10 || file.Length > MaxUploadBytes)
            throw new CartaException($"El PDF debe tener contenido y pesar como máximo {MaxUploadBytes / 1024 / 1024} MB.", 413);
        var folder = ResolveDestinationFolder(relativeFolder);
        if (!await gate.WaitAsync(0, token)) throw new CartaException("Hay una revisión en curso. Espera a que termine y vuelve a subir el PDF.", 409);
        var temp = Path.Combine(folder, ".carta-" + Guid.NewGuid().ToString("N") + ".upload");
        try
        {
            var stateFile = StatePath();
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
            await using var stateLock = new FileStream(stateFile + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var destination = Path.Combine(folder, name);
            if (File.Exists(destination)) throw new CartaException("Ya existe un PDF con ese nombre en la carpeta. Cambia el nombre del archivo y vuelve a subirlo.", 409);
            await using (var input = file.OpenReadStream())
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920]; long copied = 0; int count;
                while ((count = await input.ReadAsync(buffer, token)) != 0)
                {
                    copied += count;
                    if (copied > MaxUploadBytes) throw new CartaException("El PDF supera el tamaño máximo permitido.", 413);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                }
                await output.FlushAsync(token); output.Flush(true);
            }
            await Fingerprint(temp, true, token);
            File.Move(temp, destination, overwrite: false);
            try
            {
                await using var saved = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                return await associate(folder, destination, saved, token);
            }
            catch
            {
                if (File.Exists(destination)) File.Delete(destination);
                throw;
            }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            gate.Release();
        }
    }
    private string StatePath()
    {
        var path = Path.GetFullPath(config["Cartas:FirmasArchivo:StateFile"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "firmas-archivo.json"));
        var web = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (path.Equals(web, StringComparison.OrdinalIgnoreCase) || path.StartsWith(web + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new CartaException("El estado del verificador debe estar fuera de wwwroot.", 409);
        return path;
    }

    public async Task<string> Upload(IFormFile file, string actor, CancellationToken token)
    {
        if (!Enabled) throw new CartaException("La revisión de firmas está desactivada en el servidor.", 409);
        if (string.IsNullOrWhiteSpace(actor)) throw new CartaException("Inicia sesión para subir la carta firmada.", 401);
        var name = file.FileName;
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\') || name.EndsWith(' ') || name.Length > 240
            || !Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new CartaException("Selecciona un PDF con el nombre original de la carta, sin carpetas ni caracteres inválidos.");
        if (file.Length < 10 || file.Length > MaxUploadBytes)
            throw new CartaException($"El PDF debe tener contenido y pesar como máximo {MaxUploadBytes / 1024 / 1024} MB.");
        var folder = InputFolder();
        if (!Directory.Exists(folder)) throw new CartaException("No se puede acceder a la carpeta configurada. Revisa su ruta y permisos en el servidor.", 409);
        if (!await gate.WaitAsync(0, token)) throw new CartaException("Hay una revisión en curso. Espera a que termine y vuelve a subir el PDF.", 409);
        var temp = Path.Combine(folder, ".carta-" + Guid.NewGuid().ToString("N") + ".upload");
        try
        {
            var stateFile = StatePath();
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
            await using var stateLock = new FileStream(stateFile + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var destination = Path.Combine(folder, name);
            if (File.Exists(destination)) throw new CartaException("Ya existe un PDF con ese nombre en la carpeta. Usa Verificar firmas; no se reemplazará el archivo.", 409);

            using var scope = scopes.CreateScope();
            var (candidates, used, linkedFiles) = await scope.ServiceProvider.GetRequiredService<CartasService>().FileSignatureCandidates(token, includeSigned: true);
            if (linkedFiles.Contains(destination)) throw new CartaException("Ese archivo tiene un vínculo por referencia. Se conserva sin duplicarlo.", 409);
            var matches = candidates.Where(c => c.Filename.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) throw new CartaException(matches.Length == 0
                ? "El nombre no coincide con una carta enviada o firmada que necesite incorporar su PDF. Conserva el nombre original."
                : "El nombre coincide con varias cartas. Revisa la entrega antes de subir el PDF.", 409);

            await using (var input = file.OpenReadStream())
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920]; long copied = 0; int count;
                while ((count = await input.ReadAsync(buffer, token)) != 0)
                {
                    copied += count;
                    if (copied > MaxUploadBytes) throw new CartaException("El PDF supera el tamaño máximo permitido.", 413);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                }
                await output.FlushAsync(token); output.Flush(true);
            }
            var hash = await Fingerprint(temp, true, token);
            if (used.TryGetValue(hash, out var owners) && owners.Any(owner => owner != matches[0].Owner))
                throw new CartaException("Este PDF ya pertenece a otra carta o participante.", 409);
            if (matches[0].PreviousHash.Length > 0 && !matches[0].PreviousHash.Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new CartaException("El PDF no coincide con el archivo registrado para la firma anterior.", 409);

            var state = File.Exists(stateFile)
                ? JsonSerializer.Deserialize<FolderState>(await File.ReadAllTextAsync(stateFile, token)) ?? throw new InvalidOperationException("Estado de firmas inválido.")
                : new FolderState();
            if (!state.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) state = new FolderState { Folder = folder };
            state.Seen = new(state.Seen, StringComparer.OrdinalIgnoreCase);
            state.Baseline = new(state.Baseline, StringComparer.OrdinalIgnoreCase);
            if (!state.Initialized)
            {
                
                foreach (var existing in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                    .Where(path => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && !linkedFiles.Contains(path)))
                {
                    var info = new FileInfo(existing);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    state.Baseline.Add(await Fingerprint(existing, false, token));
                    state.Seen[info.Name] = new(info.Length, info.LastWriteTimeUtc.Ticks, DateTime.UtcNow);
                }
                state.Initialized = true;
            }
            var uploaded = new FileInfo(temp);
        
            state.Seen[name] = new(uploaded.Length, uploaded.LastWriteTimeUtc.Ticks, DateTime.UtcNow);
            await Save(stateFile, state, token);
            File.Move(temp, destination, overwrite: false);
            logger.LogInformation("PDF firmado depositado en la carpeta de entrada por {Actor}: {Filename}", actor, name);
            return name;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            finally { gate.Release(); }
        }
    }
}
