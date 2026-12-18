using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TRG2._0_VNET.Services;

public sealed record SignatureScanStatus(bool Enabled, bool Running, DateTime? CheckedAt, string Message, int Signed, string[] Issues, string[] Added);
public sealed partial class SignatureFolderMonitor(IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment environment,
    ILogger<SignatureFolderMonitor> logger, RuntimeApplicationSettings runtimeSettings) : BackgroundService
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private SignatureScanStatus last = new(false, false, null, "Sin revisiones realizadas.", 0, [], []);
    // Manual browser selection is independent of IIS access to the UNC share.
    // Opt back into the legacy server scanner explicitly when its permissions are available.
    public bool Enabled => config.GetValue<bool>("Cartas:FirmasArchivo:Enabled")
        && !config.GetValue("Cartas:FirmasArchivo:SeleccionManual", true);
    public SignatureScanStatus Status => last with { Enabled = Enabled, Running = gate.CurrentCount == 0 };
    public sealed record Observation(long Size, long Modified, DateTime SeenAt);
    public sealed class FolderState
    {
        public string Folder { get; set; } = "";
        public bool Initialized { get; set; }
        public HashSet<string> Baseline { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Observation> Seen { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
       
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(config.GetValue<int?>("Cartas:FirmasArchivo:IntervalSeconds") ?? 60, 15, 3600)), stoppingToken);
                if (Enabled) await Scan(null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Error del verificador de firmas"); }
        }
    }
    public async Task<SignatureScanStatus> Scan(string? requestedBy, CancellationToken token, bool includeExisting = false, string? onlyFilename = null, bool forceReview = false)
    {
        if (forceReview) await gate.WaitAsync(token);
        else if (!await gate.WaitAsync(0, token)) return Status with { Message = "Ya hay una revisión en curso." };
        var issues = new List<string>(); var added = new List<string>(); var signed = 0;
        void Issue(string text) { if (issues.Count < 100) issues.Add(text); }
        try
        {
            if (includeExisting && string.IsNullOrWhiteSpace(requestedBy))
                throw new InvalidOperationException("La inclusión de archivos previos requiere un administrador identificado.");
            if (!Enabled) return last = new(false, false, DateTime.UtcNow, "La revisión de firmas está desactivada. Configura la ruta y habilítala en el servidor.", 0, [], []);
            var folder = InputFolder();
            using var scope = scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<CartasService>();
            var (pending, used, linkedFiles) = await service.FileSignatureCandidates(token, includeExisting);
            var stateFile = StatePath();
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
       
            await using var stateLock = new FileStream(stateFile + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var state = File.Exists(stateFile)
                ? JsonSerializer.Deserialize<FolderState>(await File.ReadAllTextAsync(stateFile, token)) ?? throw new InvalidOperationException("El estado del verificador no es válido.")
                : new FolderState();
            state.Seen = new(state.Seen, StringComparer.OrdinalIgnoreCase);
            state.Baseline = new(state.Baseline, StringComparer.OrdinalIgnoreCase);
            if (!string.Equals(state.Folder, folder, StringComparison.OrdinalIgnoreCase)) state = new FolderState { Folder = folder };
            var files = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly)
                .Where(f => string.Equals(Path.GetExtension(f), ".pdf", StringComparison.OrdinalIgnoreCase) && !linkedFiles.Contains(f)).ToArray();
            var now = DateTime.UtcNow;
            if (!state.Initialized)
            {
       
                foreach (var file in files)
                {
                    var info = new FileInfo(file);
                    state.Baseline.Add(await Fingerprint(file, false, token));
                    state.Seen[info.Name] = new(info.Length, info.LastWriteTimeUtc.Ticks, now);
                }
                state.Initialized = true;
                if (!forceReview)
                {
                    await Save(stateFile, state, token);
                    return last = new(true, false, now, $"Carpeta inicializada: {files.Length} PDF existentes excluidos. Deposita las nuevas firmas después de esta revisión.", 0, [], []);
                }
            }
            var byName = pending.GroupBy(p => p.Filename, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
            var stableSeconds = Math.Clamp(config.GetValue<int?>("Cartas:FirmasArchivo:StableSeconds") ?? 30, 10, 3600);
            foreach (var file in files.Where(file => onlyFilename == null || Path.GetFileName(file).Equals(onlyFilename, StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(file);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { Issue(info.Name + ": se omiten enlaces."); continue; }
                    if (!state.Seen.TryGetValue(info.Name, out var previous) || previous.Size != info.Length || previous.Modified != info.LastWriteTimeUtc.Ticks)
                    {
                        previous = new(info.Length, info.LastWriteTimeUtc.Ticks, now);
                        state.Seen[info.Name] = previous;
                        if (!forceReview)
                        {
                            if (byName.ContainsKey(info.Name)) Issue(info.Name + ": esperando estabilidad; se revisará en el siguiente ciclo.");
                            continue;
                        }
                    }
                    if (!byName.TryGetValue(info.Name, out var matches)) continue;
                    if (matches.Length != 1) { Issue(info.Name + ": coincide con varias cartas pendientes; requiere revisión manual."); continue; }
                 
                    if (!forceReview && onlyFilename == null && (now - previous.SeenAt).TotalSeconds < stableSeconds) { Issue(info.Name + ": esperando que termine de copiarse; vuelve a verificar después de " + stableSeconds + " segundos."); continue; }
                    if (!includeExisting && previous.SeenAt < matches[0].SentAt) { Issue(info.Name + ": estaba en la carpeta antes del envío de esta carta."); continue; }
                    var hash = await Fingerprint(file, true, token);
                    if (used.TryGetValue(hash, out var owners) && owners.Any(owner => owner != matches[0].Owner)) { Issue(info.Name + ": este PDF ya se utilizó para otra carta o participante; no se permite reutilizarlo."); continue; }
                    if (matches[0].PreviousHash != "" && !matches[0].PreviousHash.Equals(hash, StringComparison.OrdinalIgnoreCase)) { Issue(info.Name + ": no coincide con el PDF registrado para su firma anterior."); continue; }
                    if (!includeExisting && state.Baseline.Contains(hash)) { Issue(info.Name + ": archivo existente al inicializar; requiere una revisión manual confirmada."); continue; }
                    var preexisting = state.Baseline.Contains(hash) || previous.SeenAt < matches[0].SentAt;
                    info.Refresh();
                    if (info.Length != previous.Size || info.LastWriteTimeUtc.Ticks != previous.Modified) continue;
                    using var writeScope = scopes.CreateScope();
                    var updatedSnapshot = await writeScope.ServiceProvider.GetRequiredService<CartasService>()
                        .SignFromFile(matches[0], hash, folder, requestedBy, token, includeExisting && preexisting);
                    if (updatedSnapshot != null)
                    {
                        signed++;
                        added.Add(info.Name);
                        if (!used.TryGetValue(hash, out var hashOwners)) used[hash] = hashOwners = new();
                        hashOwners.Add(matches[0].Owner);
                        
                        foreach (var key in byName.Keys.ToArray())
                            byName[key] = byName[key].Select(p => p.CartaId == matches[0].CartaId ? p with { Snapshot = updatedSnapshot } : p).ToArray();
                    }
                    else Issue(info.Name + ": la carta o su asignación cambió; se revisará nuevamente.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or CartaException)
                { Issue(Path.GetFileName(file) + ": " + ex.Message); }
            }
            var present = files.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var missing in state.Seen.Keys.Where(k => !present.Contains(k)).ToArray()) state.Seen.Remove(missing);
            await Save(stateFile, state, token);
            return last = new(true, false, now, (pending.Count == 0 ? "No hay cartas pendientes de firma ni PDF firmados por incorporar en esta revisión." : files.Length == 0 ? "No se encontraron PDF en la carpeta configurada." : $"Revisión terminada: {signed} PDF firmado(s) guardado(s) y asociado(s) a sus cartas."), signed, issues.ToArray(), added.ToArray());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo completar la revisión de firmas por archivo");
            return last = new(Enabled, false, DateTime.UtcNow, "No se completó la revisión. Comprueba la ruta, permisos y archivo de estado; se reintentará en el siguiente ciclo.", signed, issues.Append(ex.Message).Take(100).ToArray(), added.ToArray());
        }
        finally { gate.Release(); }
    }
    private async Task<string> Fingerprint(string file, bool validate, CancellationToken token)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None, 81920, true);
        var max = MaxUploadBytes;
        if (stream.Length > max) throw new InvalidOperationException("PDF excede el tamaño máximo configurado.");
        if (validate)
        {
            if (stream.Length < 10) throw new InvalidOperationException("PDF vacío o incompleto.");
            var header = new byte[5]; await stream.ReadExactlyAsync(header, token);
            stream.Position = Math.Max(0, stream.Length - 2048);
            var tail = new byte[(int)(stream.Length - stream.Position)]; await stream.ReadExactlyAsync(tail, token);
            if (Encoding.ASCII.GetString(header) != "%PDF-" || !Encoding.ASCII.GetString(tail).Contains("%%EOF"))
                throw new InvalidOperationException("No se reconoce un PDF completo (cabecera/fin).");
            stream.Position = 0;
        }
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }
    private static async Task Save(string path, FolderState state, CancellationToken token)
    {
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state), token);
        File.Move(temp, path, true);
    }
}
