using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Univalle.Emergencias.Api.Identity;
using Xunit;

namespace Univalle.Emergencias.Tests;

public sealed class VerificationEmailTests
{
    private static readonly DateTimeOffset Expires = new(2026, 11, 30, 18, 15, 0, TimeSpan.Zero);

    [Fact]
    public async Task SmtpSenderDeliversTheCodeInTextAndHtml()
    {
        using var server = new FakeSmtpServer();
        var sender = Sender(new SmtpSettings
        {
            Host = "127.0.0.1", Port = server.Port, EnableSsl = false,
            FromAddress = "emergencias@univalle.edu", TimeoutSeconds = 10
        });

        await sender.SendVerificationCodeAsync("persona@gmail.com", "persona.uno", "482913", Expires);
        var data = await server.Received;

        Assert.Contains("MAIL FROM:<emergencias@univalle.edu>", server.Commands);
        Assert.Contains("RCPT TO:<persona@gmail.com>", server.Commands);
        Assert.Contains("482913", DecodeAll(data));
        Assert.Contains("text/html", data);
        Assert.Contains("text/plain", data);
        // 18:15 UTC es 14:15 en Bolivia.
        Assert.Contains("14:15", DecodeAll(data));
    }

    [Fact]
    public async Task MissingOrInvalidConfigurationIsReportedWithoutSending()
    {
        await Assert.ThrowsAsync<VerificationEmailUnavailableException>(() =>
            Sender(new SmtpSettings()).SendVerificationCodeAsync("a@b.test", "a", "123456", Expires));
        Assert.Contains(new SmtpSettings { Host = "smtp.gmail.com", FromAddress = "x@gmail.com", Port = 465 }.Problems(),
            x => x.Contains("587"));
        Assert.Contains(new SmtpSettings { Host = "smtp.gmail.com", FromAddress = "x@gmail.com", Username = "x@gmail.com" }.Problems(),
            x => x.Contains("Email__Smtp__Password"));
        Assert.Empty(new SmtpSettings { Host = "smtp.gmail.com", FromAddress = "x@gmail.com",
            Username = "x@gmail.com", Password = "app-password" }.Problems());
        Assert.DoesNotContain("app-password", new SmtpSettings { Host = "smtp.gmail.com", FromAddress = "x@gmail.com",
            Username = "x@gmail.com", Password = "app-password" }.Describe());
    }

    [Fact]
    public async Task UnreachableServerBecomesAnUnavailableSender()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var sender = Sender(new SmtpSettings
        {
            Host = "127.0.0.1", Port = port, EnableSsl = false, FromAddress = "x@univalle.edu", TimeoutSeconds = 5
        });
        await Assert.ThrowsAsync<VerificationEmailUnavailableException>(() =>
            sender.SendVerificationCodeAsync("a@b.test", "a", "123456", Expires));
    }

    private static SmtpVerificationEmailSender Sender(SmtpSettings settings) =>
        new(Options.Create(settings), NullLogger<SmtpVerificationEmailSender>.Instance);

    private static string DecodeAll(string mime)
    {
        // Las partes llegan en base64 o quoted-printable; se decodifican las líneas base64 que se puedan.
        var builder = new StringBuilder(mime);
        foreach (var line in mime.Split("\r\n"))
        {
            try { builder.Append(Encoding.UTF8.GetString(Convert.FromBase64String(line))); }
            catch (FormatException) { }
        }
        return builder.ToString();
    }

    /// <summary>Servidor SMTP mínimo en memoria: acepta una sesión sin TLS y guarda el mensaje.</summary>
    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Commands { get; } = [];
        public int Port { get; }
        public Task<string> Received => received.Task.WaitAsync(TimeSpan.FromSeconds(15));

        public FakeSmtpServer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(ServeAsync);
        }

        private async Task ServeAsync()
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 fake.smtp ESMTP");
                var data = new StringBuilder();
                while (await reader.ReadLineAsync() is { } line)
                {
                    Commands.Add(line);
                    var verb = line.Split(' ')[0].ToUpperInvariant();
                    if (verb is "EHLO" or "HELO") await writer.WriteLineAsync("250 fake.smtp");
                    else if (verb is "MAIL" or "RCPT") await writer.WriteLineAsync("250 OK");
                    else if (verb == "DATA")
                    {
                        await writer.WriteLineAsync("354 Fin con <CRLF>.<CRLF>");
                        while (await reader.ReadLineAsync() is { } body && body != ".") data.Append(body).Append("\r\n");
                        await writer.WriteLineAsync("250 Recibido");
                        received.TrySetResult(data.ToString());
                    }
                    else if (verb == "QUIT") { await writer.WriteLineAsync("221 Adiós"); break; }
                    else await writer.WriteLineAsync("250 OK");
                }
            }
            catch (Exception ex) { received.TrySetException(ex); }
        }

        public void Dispose() => listener.Stop();
    }
}
