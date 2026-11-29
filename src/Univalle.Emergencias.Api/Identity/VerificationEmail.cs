using System.Net;
using System.Net.Mail;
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
/// Remitente configurado para la aplicación (sección <c>Email:Smtp</c>). Las credenciales se pasan
/// por variables de entorno, por ejemplo <c>Email__Smtp__Password</c>; nunca se guardan en el repositorio.
/// </summary>
public sealed class SmtpSettings
{
    public const string Section = "Email:Smtp";
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? FromAddress { get; set; }
    public string FromName { get; set; } = "UNIVALLE Emergencias";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);
}

public sealed class SmtpVerificationEmailSender(IOptions<SmtpSettings> options) : IVerificationEmailSender
{
    public async Task SendVerificationCodeAsync(
        string email, string username, string code, DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (!settings.IsConfigured)
            throw new VerificationEmailUnavailableException("El remitente de correo no está configurado.");
        using var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress!, settings.FromName),
            Subject = "Código de verificación — UNIVALLE Emergencias",
            Body = VerificationEmailText.Body(username, code, expiresAtUtc),
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(email));
        using var client = new SmtpClient(settings.Host!, settings.Port) { EnableSsl = settings.EnableSsl };
        if (!string.IsNullOrEmpty(settings.Username))
            client.Credentials = new NetworkCredential(settings.Username, settings.Password);
        try
        {
            await client.SendMailAsync(message, cancellationToken);
        }
        catch (SmtpException ex)
        {
            throw new VerificationEmailUnavailableException("El remitente de correo rechazó el envío.", ex);
        }
    }
}

/// <summary>
/// Envío de prueba para Development mientras el equipo no elija el remitente: escribe el código en
/// el registro de la API en lugar de enviarlo. No se registra fuera de Development.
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

internal static class VerificationEmailText
{
    public static string Body(string username, string code, DateTimeOffset expiresAtUtc) =>
        $"Hola {username}:\n\n" +
        $"Tu código de verificación es {code}.\n" +
        $"Vence a las {expiresAtUtc.ToOffset(TimeSpan.FromHours(-4)):HH:mm} (hora de Bolivia) y solo puede usarse una vez.\n\n" +
        "Si no solicitaste esta cuenta, ignora este mensaje.\n\nUNIVALLE Emergencias";
}
