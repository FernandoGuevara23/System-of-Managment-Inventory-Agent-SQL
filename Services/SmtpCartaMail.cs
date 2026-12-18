using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Json.Nodes;
namespace TRG2._0_VNET.Services;

public sealed class CartaMailException(string message) : Exception(message);

public sealed class SmtpCartaMail(IConfiguration configuration, RuntimeApplicationSettings runtimeSettings,
    ILogger<SmtpCartaMail>? logger = null) : ICartaMail
{
    public MailMessage Message(JsonObject snapshot, IReadOnlyCollection<string> recipients, byte[] attachment, string filename)
    {
        var recipientName = CartasService.S(snapshot["nombre_titular"]);
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cartas", "correo.html"))
            .Replace("{nombre}", WebUtility.HtmlEncode(recipientName));
        var message = CreateMessage(snapshot, recipients,
            $"Carta Responsiva - {recipientName} - {CartasService.S(snapshot["hostname"])}",
            "Adjunto se encuentra la carta responsiva del equipo asignado.", html);
        try
        {
            message.Attachments.Add(new Attachment(new MemoryStream(attachment, writable: false), filename, MediaTypeNames.Application.Pdf));
            return message;
        }
        catch { message.Dispose(); throw; }
    }

    public MailMessage ReminderMessage(JsonObject snapshot, string recipient, string letterName)
    {
        var name = CartasService.S(snapshot["nombre_titular"]);
        var safeName = WebUtility.HtmlEncode(name);
        var safeLetterName = WebUtility.HtmlEncode(letterName);
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cartas", "recordatorio-firma.html"))
            .Replace("{nombre}", safeName)
            .Replace("{nombreCarta}", safeLetterName);
        var body = $"Buen día {name},\n\nAún no has firmado tu carta responsiva {letterName}. Si todavía no has pasado por tu equipo, cuando la firmes aprovechamos para entregártelo.";
        return CreateMessage(snapshot, [recipient], $"Recordatorio de firma - {letterName}", body, html);
    }

    private MailMessage CreateMessage(JsonObject snapshot, IReadOnlyCollection<string> recipients, string subject, string body, string html)
    {
        var settings = runtimeSettings.GetMail();
        var sender = settings.Sender.Length > 0 ? settings.Sender : settings.Username;
        if (sender.Length == 0) throw new InvalidOperationException("Falta configurar el remitente SMTP.");
        var message = new MailMessage { From = new MailAddress(sender), Subject = subject, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8, Body = body };
        try
        {
            foreach (var address in recipients.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct()) message.To.Add(address);
            if (message.To.Count == 0) throw new InvalidOperationException("No se recibió ningún destinatario.");
            var addresses = new HashSet<string>(message.To.Select(address => address.Address), StringComparer.OrdinalIgnoreCase);
            foreach (var item in settings.CcEmails)
            {
                if (string.IsNullOrWhiteSpace(item)) continue;
                var address = new MailAddress(item.Trim());
                if (addresses.Add(address.Address)) message.CC.Add(address);
            }
            var view = AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, MediaTypeNames.Text.Html);
            var logo = Path.Combine(AppContext.BaseDirectory, "Cartas", "Marquardt.jpg");
            if (File.Exists(logo)) view.LinkedResources.Add(new LinkedResource(logo, MediaTypeNames.Image.Jpeg) { ContentId = "logoMarquardt" });
            message.AlternateViews.Add(view);
            return message;
        }
        catch { message.Dispose(); throw; }
    }

    public Task Send(JsonObject snapshot, IReadOnlyCollection<string> recipients, byte[] attachment, string filename) =>
        SendWithSmtp(() => Message(snapshot, recipients, attachment, filename), filename);

    public Task SendReminder(JsonObject snapshot, string recipient, string letterName) =>
        SendWithSmtp(() => ReminderMessage(snapshot, recipient, letterName), "recordatorio de firma");

    private async Task SendWithSmtp(Func<MailMessage> createMessage, string filename)
    {
        var settings = runtimeSettings.GetMail();
        var server = settings.Server.Trim(); var user = settings.Username.Trim();
        var password = settings.Password;
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password))
            throw new CartaMailException("Falta configurar SMTP_SERVER, SMTP_USERNAME o SMTP_PASSWORD en la configuración de producción.");
        var port = settings.Port;
        if (port is < 1 or > 65535)
            throw new CartaMailException("SMTP_PORT no es válido. Configura el puerto indicado por TI.");
        var tls = settings.UseTls;
        if (port == 465)
            throw new CartaMailException("Este transporte usa STARTTLS, normalmente en el puerto 587; no admite TLS implícito del puerto 465.");
        var seconds = int.TryParse(configuration["Mail:SMTP_TIMEOUT_SECONDS"] ?? configuration["SMTP_TIMEOUT_SECONDS"] ?? Environment.GetEnvironmentVariable("SMTP_TIMEOUT_SECONDS"), out var configuredTimeout) ? Math.Clamp(configuredTimeout, 10, 120) : 30;
        try
        {
            using var message = createMessage();
            using var smtp = new SmtpClient(server, port) {
                DeliveryMethod = SmtpDeliveryMethod.Network, EnableSsl = tls, UseDefaultCredentials = false,
                Credentials = new NetworkCredential(user, password), Timeout = seconds * 1000
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            await smtp.SendMailAsync(message, timeout.Token);
            logger?.LogInformation("SMTP aceptó el correo. Servidor={Server}:{Port}; remitente={Sender}; archivo={Filename}", server, port, message.From?.Address, filename);
        }
        catch (Exception error)
        {
            var detail = (error.Message + " " + error.InnerException?.Message).Replace(password, "[oculto]", StringComparison.Ordinal)
                .Replace('\r', ' ').Replace('\n', ' ');
            logger?.LogError("Fallo SMTP. Servidor={Server}:{Port}; TLS={Tls}; código={Code}; tipo={Type}; detalle={Detail}",
                server, port, tls, error is SmtpException smtpError ? (int)smtpError.StatusCode : 0, error.GetType().Name, detail[..Math.Min(detail.Length, 1500)]);
            throw new CartaMailException(Explain(error));
        }
    }

    private static string Explain(Exception error)
    {
        if (error is SmtpFailedRecipientException)
            return "SMTP rechazó uno o más destinatarios, incluidas las copias. El envío pudo ser parcial; verifica la recepción antes de reenviar.";
        if (error is OperationCanceledException or TimeoutException)
            return "SMTP no respondió a tiempo. No se pudo confirmar el envío; verifica la recepción antes de reenviar.";
        var detail = error.Message + " " + error.InnerException?.Message;
        if (detail.Contains("5.7.60", StringComparison.OrdinalIgnoreCase) || detail.Contains("SendAsDenied", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("send as", StringComparison.OrdinalIgnoreCase))
            return "SMTP rechazó el remitente. La cuenta SMTP necesita permiso Enviar como sobre el buzón configurado en MAIL_DEFAULT_SENDER.";
        if (detail.Contains("535", StringComparison.OrdinalIgnoreCase) || detail.Contains("5.7.3", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("5.7.57", StringComparison.OrdinalIgnoreCase) || detail.Contains("5.7.139", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("authentication", StringComparison.OrdinalIgnoreCase))
            return "SMTP rechazó la autenticación. Verifica el servidor, las credenciales y que TI permita el método SMTP de esta cuenta.";
        if (detail.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase) || detail.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            return "No se pudo establecer la conexión TLS con SMTP. Revisa el servidor, el puerto y su certificado.";
        if (error is FormatException) return "Hay una dirección de correo inválida en destinatarios, remitente o CC_EMAILS.";
        if (error is FileNotFoundException or DirectoryNotFoundException) return "Falta la plantilla del correo en la publicación. Revisa la carpeta Cartas.";
        return "No se pudo confirmar el envío SMTP. Revisa el registro del servidor y la recepción antes de reenviar.";
    }
}
