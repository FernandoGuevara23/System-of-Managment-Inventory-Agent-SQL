using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace TRG2._0_VNET.Services;

public sealed record MailRuntimeSettings(string Server, int Port, bool UseTls, string Username, string? Password,
    string Sender, string[] CcEmails);

public sealed record RuntimeSettingsView(string SmtpServer, int SmtpPort, bool SmtpUseTls, string SmtpUsername,
    string MailDefaultSender, string[] CcEmails, bool PasswordConfigured, string SignatureFolder,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SmtpPasswordForTesting = null);

public sealed record RuntimeSettingsUpdate(string SmtpServer, int SmtpPort, bool SmtpUseTls, string SmtpUsername,
    string? SmtpPassword, string MailDefaultSender, string[]? CcEmails, string SignatureFolder);

public sealed class RuntimeApplicationSettings
{
    private sealed record StoredSettings(string SmtpServer, int SmtpPort, bool SmtpUseTls, string SmtpUsername,
        string? ProtectedSmtpPassword, string MailDefaultSender, string[]? CcEmails, string SignatureFolder, int Version);

    private const int CurrentVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IConfiguration configuration;
    private readonly IHostEnvironment environment;
    private readonly IDataProtector protector;
    private readonly string filePath;
    private readonly SemaphoreSlim writeGate = new(1, 1);

    public RuntimeApplicationSettings(IConfiguration configuration, IHostEnvironment environment,
        IDataProtectionProvider dataProtection)
    {
        this.configuration = configuration;
        this.environment = environment;
        protector = dataProtection.CreateProtector("TRG2.RuntimeApplicationSettings.SMTP.Password.v1");
        filePath = Path.GetFullPath(configuration["RuntimeSettings:FilePath"]
            ?? Path.Combine(environment.ContentRootPath, "App_Data", "runtime-settings.json"));
        EnsureOutsideWebRoot(filePath);
    }

    public MailRuntimeSettings GetMail()
    {
        var saved = Read();
        var password = saved?.ProtectedSmtpPassword is { Length: > 0 } protectedPassword
            ? protector.Unprotect(protectedPassword)
            : Setting("SMTP_PASSWORD");
        var configuredCcEmails = configuration.GetSection("Mail:CC_EMAILS").GetChildren()
            .Select(x => x.Value).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).ToArray();
        var ccEmails = saved is { Version: >= CurrentVersion }
            ? saved.CcEmails ?? []
            : saved?.CcEmails is { Length: > 0 } savedCcEmails ? savedCcEmails : configuredCcEmails;
        var sender = !string.IsNullOrWhiteSpace(saved?.MailDefaultSender)
            ? saved.MailDefaultSender
            : Setting("MAIL_DEFAULT_SENDER") ?? saved?.SmtpUsername ?? Setting("SMTP_USERNAME") ?? "";

        return new MailRuntimeSettings(
            saved?.SmtpServer ?? Setting("SMTP_SERVER") ?? "",
            saved?.SmtpPort ?? ParsePort(Setting("SMTP_PORT"), 587),
            saved?.SmtpUseTls ?? ParseTls(Setting("SMTP_USE_TLS"), true),
            saved?.SmtpUsername ?? Setting("SMTP_USERNAME") ?? "",
            password,
            sender,
            ccEmails);
    }

    public string GetSignatureFolder() => Read()?.SignatureFolder
        ?? configuration["Cartas:FirmasArchivo:Folder"] ?? "";

    public RuntimeSettingsView GetView(bool includePasswordForTesting = false)
    {
        var mail = GetMail();
        return new RuntimeSettingsView(mail.Server, mail.Port, mail.UseTls, mail.Username, mail.Sender,
            mail.CcEmails, !string.IsNullOrWhiteSpace(mail.Password), GetSignatureFolder(),
            includePasswordForTesting ? mail.Password : null);
    }

    public async Task<RuntimeSettingsView> SaveAsync(RuntimeSettingsUpdate update, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var server = Required(update.SmtpServer, "El servidor SMTP es obligatorio.", 255);
        if (update.SmtpPort is < 1 or > 65535 || update.SmtpPort == 465)
            throw new ArgumentException("El puerto SMTP debe estar entre 1 y 65535; este transporte no admite el puerto 465.");
        var username = Required(update.SmtpUsername, "El usuario SMTP es obligatorio.", 320);
        var sender = ValidateEmail(update.MailDefaultSender, "El remitente SMTP");
        var ccEmails = (update.CcEmails ?? []).Select(x => ValidateEmail(x, "Una dirección CC"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ccEmails.Length > 50) throw new ArgumentException("Se permiten hasta 50 direcciones CC.");
        var folder = ValidateFolder(update.SignatureFolder);

        await writeGate.WaitAsync(token);
        try
        {
            var previous = Read();
            var password = string.IsNullOrWhiteSpace(update.SmtpPassword)
                ? previous?.ProtectedSmtpPassword is { Length: > 0 } encrypted
                    ? protector.Unprotect(encrypted)
                    : Setting("SMTP_PASSWORD")
                : update.SmtpPassword;
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("La contraseña SMTP es obligatoria la primera vez que se guarda la configuración.");
            if (password.Length > 2048) throw new ArgumentException("La contraseña SMTP supera el tamaño permitido.");

            var stored = new StoredSettings(server, update.SmtpPort, update.SmtpUseTls, username,
                protector.Protect(password), sender, ccEmails, folder, CurrentVersion);
            await WriteAtomically(stored, token);
        }
        finally { writeGate.Release(); }

        return GetView();
    }

    public async Task<RuntimeSettingsView> SaveSignatureFolderAsync(string? signatureFolder, CancellationToken token = default)
    {
        var folder = ValidateFolder(signatureFolder);
        await writeGate.WaitAsync(token);
        try
        {
            var previous = Read();
            var mail = GetMail();
            var stored = new StoredSettings(
                previous?.SmtpServer ?? mail.Server,
                previous?.SmtpPort ?? mail.Port,
                previous?.SmtpUseTls ?? mail.UseTls,
                previous?.SmtpUsername ?? mail.Username,
                previous?.ProtectedSmtpPassword ?? (string.IsNullOrWhiteSpace(mail.Password) ? null : protector.Protect(mail.Password)),
                previous?.MailDefaultSender ?? mail.Sender,
                previous?.CcEmails ?? mail.CcEmails,
                folder,
                CurrentVersion);
            await WriteAtomically(stored, token);
        }
        finally { writeGate.Release(); }

        return GetView();
    }

    private StoredSettings? Read()
    {
        if (!File.Exists(filePath)) return null;
        var json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<StoredSettings>(json, JsonOptions)
            ?? throw new InvalidOperationException("El archivo de configuración runtime está vacío o no es válido.");
    }

    private async Task WriteAtomically(StoredSettings settings, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            await using (var writer = new StreamWriter(stream))
            {
                await writer.WriteAsync(json.AsMemory(), token);
                await writer.FlushAsync(token);
                stream.Flush(true);
            }
            File.Move(temporaryPath, filePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private string? Setting(string key) => configuration["Mail:" + key] ?? configuration[key] ?? Environment.GetEnvironmentVariable(key);

    private string ValidateFolder(string? value)
    {
        var configured = Required(value, "La ruta de la carpeta de PDFs firmados es obligatoria.", 1024);
        if (!Path.IsPathFullyQualified(configured))
            throw new ArgumentException("La ruta debe ser absoluta o UNC y existir en el servidor.");
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        EnsureOutsideWebRoot(fullPath);
        var permanentFolder = configuration["Cartas:FirmasArchivo:StorageFolder"];
        var storageSharesInbox = configuration.GetValue<bool>("Cartas:FirmasArchivo:SeleccionManual")
            && !configuration.GetValue<bool>("Cartas:FirmasArchivo:Enabled");
        if (!storageSharesInbox && !string.IsNullOrWhiteSpace(permanentFolder)
            && fullPath.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(permanentFolder)), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("La carpeta de entrada debe ser distinta al almacenamiento con el escáner habilitado.");
        try
        {
            if (!Directory.Exists(fullPath)) throw new ArgumentException("La carpeta no existe o no está accesible desde el servidor.");
            _ = Directory.EnumerateFileSystemEntries(fullPath).Take(1).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new ArgumentException("No se puede leer la carpeta. Verifica la ruta y los permisos de la cuenta del servidor.", ex);
        }
        return fullPath;
    }

    private void EnsureOutsideWebRoot(string path)
    {
        var webRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "wwwroot"));
        var fullPath = Path.GetFullPath(path);
        if (fullPath.Equals(webRoot, StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("La configuración runtime y las firmas deben permanecer fuera de wwwroot.");
    }

    private static string Required(string? value, string error, int maxLength)
    {
        var result = value?.Trim();
        if (string.IsNullOrWhiteSpace(result) || result.Length > maxLength || result.Contains('\r') || result.Contains('\n'))
            throw new ArgumentException(error);
        return result;
    }

    private static string ValidateEmail(string? value, string label)
    {
        var result = Required(value, $"{label} no es válida.", 320);
        try { return new MailAddress(result).Address; }
        catch (FormatException ex) { throw new ArgumentException($"{label} no es válida.", ex); }
    }

    private static int ParsePort(string? value, int fallback) => int.TryParse(value, out var port) && port is >= 1 and <= 65535 ? port : fallback;

    private static bool ParseTls(string? value, bool fallback) => value?.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" => true,
        "false" or "0" or "no" => false,
        _ => fallback
    };
}
