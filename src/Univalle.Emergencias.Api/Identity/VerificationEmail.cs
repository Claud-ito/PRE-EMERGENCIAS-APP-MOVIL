using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using Microsoft.Extensions.Options;

namespace Univalle.Emergencias.Api.Identity;

/// <summary>Envía el código de un solo uso que confirma que la persona controla el correo (RF01).</summary>
public interface IVerificationEmailSender
{
    Task SendVerificationCodeAsync(
        string email, string username, string code, DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>El remitente no está configurado o rechazó el envío.</summary>
public sealed class VerificationEmailUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Remitente SMTP de la aplicación (sección <c>Email:Smtp</c>). Sirve para Gmail, Outlook/Microsoft 365,
/// Brevo, SendGrid o el correo institucional. Las credenciales se pasan por variables de entorno, por
/// ejemplo <c>Email__Smtp__Password</c>; nunca se guardan en el repositorio.
/// </summary>
public sealed class SmtpSettings
{
    public const string Section = "Email:Smtp";
    public string? Host { get; set; }
    public int Port { get; set; } = 587;

    /// <summary>STARTTLS en el puerto 587. El puerto 465 (SSL implícito) no es compatible con SmtpClient.</summary>
    public bool EnableSsl { get; set; } = true;
    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>Dirección que verá el destinatario. En Gmail debe ser la misma cuenta (o un alias verificado).</summary>
    public string? FromAddress { get; set; }
    public string FromName { get; set; } = "UNIVALLE Emergencias";
    public int TimeoutSeconds { get; set; } = 20;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);

    /// <summary>Problemas de configuración que impedirían enviar; vacío si está lista.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Host)) problems.Add("Falta Email:Smtp:Host.");
        if (string.IsNullOrWhiteSpace(FromAddress)) problems.Add("Falta Email:Smtp:FromAddress.");
        else if (!MailAddress.TryCreate(FromAddress, out _)) problems.Add("Email:Smtp:FromAddress no es un correo válido.");
        if (Port is <= 0 or > 65535) problems.Add("Email:Smtp:Port no es válido.");
        if (Port == 465) problems.Add("Usa el puerto 587 con EnableSsl=true; el 465 no es compatible.");
        if (!string.IsNullOrWhiteSpace(Username) && string.IsNullOrEmpty(Password))
            problems.Add("Falta Email:Smtp:Password (variable de entorno Email__Smtp__Password).");
        if (TimeoutSeconds is < 1 or > 120) problems.Add("Email:Smtp:TimeoutSeconds debe estar entre 1 y 120.");
        return problems;
    }

    /// <summary>Descripción sin secretos para el registro de arranque.</summary>
    public string Describe() =>
        $"{Host}:{Port} (SSL={(EnableSsl ? "sí" : "no")}) desde {FromAddress}" +
        (string.IsNullOrWhiteSpace(Username) ? " sin autenticación" : " con autenticación");
}

public sealed class SmtpVerificationEmailSender(
    IOptions<SmtpSettings> options,
    ILogger<SmtpVerificationEmailSender> logger) : IVerificationEmailSender
{
    public async Task SendVerificationCodeAsync(
        string email, string username, string code, DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var problems = settings.Problems();
        if (problems.Count > 0)
            throw new VerificationEmailUnavailableException(
                "El remitente de correo no está configurado: " + string.Join(" ", problems));

        using var message = VerificationEmailText.Create(settings, email, username, code, expiresAtUtc);
        using var client = new SmtpClient(settings.Host!, settings.Port)
        {
            EnableSsl = settings.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = settings.TimeoutSeconds * 1000,
            UseDefaultCredentials = false
        };
        if (!string.IsNullOrEmpty(settings.Username))
            client.Credentials = new NetworkCredential(settings.Username, settings.Password);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            await client.SendMailAsync(message, timeout.Token);
            logger.LogInformation("Código de verificación enviado por SMTP ({Host}).", settings.Host);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new VerificationEmailUnavailableException("El servidor de correo no respondió a tiempo.", ex);
        }
        catch (SmtpException ex)
        {
            throw new VerificationEmailUnavailableException(
                $"El servidor de correo rechazó el envío ({ex.StatusCode}).", ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or System.Net.Sockets.SocketException or FormatException)
        {
            throw new VerificationEmailUnavailableException("No se pudo conectar con el servidor de correo.", ex);
        }
    }
}

/// <summary>
/// Envío de prueba para Development mientras no haya remitente configurado: escribe el código en el
/// registro de la API en lugar de enviarlo. No se registra fuera de Development.
/// </summary>
public sealed class LoggingVerificationEmailSender(ILogger<LoggingVerificationEmailSender> logger)
    : IVerificationEmailSender
{
    public Task SendVerificationCodeAsync(
        string email, string username, string code, DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        logger.LogWarning(
            "[DEV] Código de verificación para {Email} ({Username}): {Code}. Vence {ExpiresAtUtc:O}. " +
            "Envío de prueba: configura Email:Smtp para enviar correos reales.",
            email, username, code, expiresAtUtc);
        return Task.CompletedTask;
    }
}

public static class VerificationEmailRegistration
{
    /// <summary>
    /// Con <c>Email:Smtp:Host</c> se usa el remitente real en cualquier entorno. Sin él, Development
    /// escribe el código en el registro y los demás entornos responden 503 hasta configurarlo.
    /// </summary>
    public static IServiceCollection AddVerificationEmail(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.Configure<SmtpSettings>(configuration.GetSection(SmtpSettings.Section));
        if (environment.IsDevelopment() && string.IsNullOrWhiteSpace(configuration["Email:Smtp:Host"]))
            services.AddScoped<IVerificationEmailSender, LoggingVerificationEmailSender>();
        else
            services.AddScoped<IVerificationEmailSender, SmtpVerificationEmailSender>();
        return services;
    }

    /// <summary>Informa al arrancar qué remitente está activo, sin mostrar credenciales.</summary>
    public static void LogVerificationEmailStatus(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Univalle.Emergencias.Email");
        var settings = app.Services.GetRequiredService<IOptions<SmtpSettings>>().Value;
        if (app.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(settings.Host))
        {
            logger.LogWarning("Remitente de correo: modo de prueba. Los códigos se escriben en este registro.");
            return;
        }
        var problems = settings.Problems();
        if (problems.Count == 0)
            logger.LogInformation("Remitente de correo SMTP: {Sender}.", settings.Describe());
        else
            logger.LogError("Remitente de correo sin configurar; el registro responderá 503. {Problems}",
                string.Join(" ", problems));
    }
}

/// <summary>
/// Comando de consola <c>--send-test-email correo@dominio</c>: envía un código de muestra con el
/// remitente configurado para comprobar host, puerto y credenciales antes de usar la app.
/// </summary>
public static class VerificationEmailDiagnostics
{
    public const string Command = "--send-test-email";

    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        var index = Array.IndexOf(args, Command);
        var to = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        if (to is null || !MailAddress.TryCreate(to, out _))
        {
            Console.Error.WriteLine($"Uso: dotnet run --project src/Univalle.Emergencias.Api -- {Command} correo@dominio");
            return 2;
        }
        await using var scope = app.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<IVerificationEmailSender>();
        if (sender is LoggingVerificationEmailSender)
        {
            Console.Error.WriteLine("No hay remitente SMTP configurado (Email__Smtp__Host). Revisa docs/AL06_Remitente_Correo.md.");
            return 1;
        }
        try
        {
            await sender.SendVerificationCodeAsync(to, "prueba", "123456", DateTimeOffset.UtcNow.AddMinutes(15));
            Console.WriteLine($"Correo de prueba enviado a {to}. Revisa la bandeja de entrada y la carpeta de spam.");
            return 0;
        }
        catch (VerificationEmailUnavailableException ex)
        {
            Console.Error.WriteLine("No se pudo enviar: " + ex.Message);
            if (ex.InnerException is not null) Console.Error.WriteLine("Detalle: " + ex.InnerException.Message);
            return 1;
        }
    }
}

internal static class VerificationEmailText
{
    private static readonly TimeSpan Bolivia = TimeSpan.FromHours(-4);

    public static string Body(string username, string code, DateTimeOffset expiresAtUtc) =>
        $"Hola {username}:\n\n" +
        $"Tu código de verificación es {code}.\n" +
        $"Vence a las {expiresAtUtc.ToOffset(Bolivia):HH:mm} (hora de Bolivia) y solo puede usarse una vez.\n\n" +
        "Si no solicitaste esta cuenta, ignora este mensaje.\n\nUNIVALLE Emergencias";

    public static string Html(string username, string code, DateTimeOffset expiresAtUtc)
    {
        var name = WebUtility.HtmlEncode(username);
        var until = expiresAtUtc.ToOffset(Bolivia).ToString("HH:mm");
        return $"""
            <!doctype html>
            <html lang="es"><body style="margin:0;padding:24px;background:#f4f5f7;font-family:Arial,Helvetica,sans-serif;color:#1f2933">
              <table role="presentation" width="100%" style="max-width:480px;margin:0 auto;background:#ffffff;border-radius:8px;padding:24px">
                <tr><td>
                  <p style="margin:0 0 4px;font-size:13px;color:#b42318;font-weight:bold">UNIVALLE Emergencias</p>
                  <h1 style="margin:0 0 16px;font-size:20px">Código de verificación</h1>
                  <p style="margin:0 0 16px">Hola {name}:</p>
                  <p style="margin:0 0 8px">Usa este código para terminar tu registro:</p>
                  <p style="margin:0 0 16px;font-size:32px;letter-spacing:8px;font-weight:bold">{code}</p>
                  <p style="margin:0 0 16px">Vence a las <strong>{until}</strong> (hora de Bolivia) y solo puede usarse una vez.</p>
                  <p style="margin:0;font-size:13px;color:#52606d">Si no solicitaste esta cuenta, ignora este mensaje.</p>
                </td></tr>
              </table>
            </body></html>
            """;
    }

    public static MailMessage Create(
        SmtpSettings settings, string email, string username, string code, DateTimeOffset expiresAtUtc)
    {
        var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress!, settings.FromName),
            Subject = $"{code} es tu código de verificación — UNIVALLE Emergencias",
            Body = Body(username, code, expiresAtUtc),
            IsBodyHtml = false,
            BodyEncoding = System.Text.Encoding.UTF8,
            SubjectEncoding = System.Text.Encoding.UTF8
        };
        message.To.Add(new MailAddress(email));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            Html(username, code, expiresAtUtc), System.Text.Encoding.UTF8, MediaTypeNames.Text.Html));
        return message;
    }
}
