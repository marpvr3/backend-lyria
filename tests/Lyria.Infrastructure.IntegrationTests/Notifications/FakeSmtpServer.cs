using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lyria.Infrastructure.IntegrationTests.Notifications;

/// <summary>
/// Servidor SMTP mínimo en localhost para ejercer las fases reales de MailKit sin enviar
/// correo a un proveedor externo.
/// </summary>
/// <remarks>
/// Acepta una sola conversación sin cifrar. Con <paramref name="rejectRecipient"/> responde
/// 550 al destinatario, que es el rechazo típico de un buzón inexistente.
/// </remarks>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly bool _rejectRecipient;
    private readonly string? _username;
    private readonly string? _password;
    private readonly Task _serving;

    public FakeSmtpServer(
        bool rejectRecipient = false,
        string? username = null,
        string? password = null)
    {
        _rejectRecipient = rejectRecipient;
        _username = username;
        _password = password;
        _listener.Start();
        _serving = ServeAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public bool MessageAccepted { get; private set; }

    /// <summary>
    /// Indica si el cliente se autenticó con las credenciales esperadas.
    /// </summary>
    public bool Authenticated { get; private set; }

    private async Task ServeAsync()
    {
        try
        {
            using TcpClient client = await _listener.AcceptTcpClientAsync();
            await using NetworkStream stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);

            await WriteAsync(stream, "220 fake.smtp ESMTP");

            bool inData = false;

            while (await reader.ReadLineAsync() is { } line)
            {
                if (inData)
                {
                    if (line == ".")
                    {
                        inData = false;
                        MessageAccepted = true;
                        await WriteAsync(stream, "250 2.0.0 Queued");
                    }

                    continue;
                }

                string command = line.Split(' ')[0].ToUpperInvariant();

                switch (command)
                {
                    case "EHLO":
                    case "HELO":
                        await WriteAsync(
                            stream,
                            _username is null ? "250 fake.smtp" : "250-fake.smtp\r\n250 AUTH PLAIN");
                        break;
                    case "AUTH":
                        await AuthenticateAsync(stream, reader, line);
                        break;
                    case "MAIL":
                        await WriteAsync(stream, "250 2.1.0 Ok");
                        break;
                    case "RCPT":
                        await WriteAsync(
                            stream,
                            _rejectRecipient ? "550 5.1.1 Mailbox unavailable" : "250 2.1.5 Ok");
                        break;
                    case "DATA":
                        inData = true;
                        await WriteAsync(stream, "354 End data with <CR><LF>.<CR><LF>");
                        break;
                    case "QUIT":
                        await WriteAsync(stream, "221 2.0.0 Bye");
                        return;
                    default:
                        await WriteAsync(stream, "250 Ok");
                        break;
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException or SocketException)
        {
            // El cliente cerró la conexión o el servidor se detuvo: fin de la conversación.
        }
    }

    private async Task AuthenticateAsync(NetworkStream stream, StreamReader reader, string line)
    {
        string[] parts = line.Split(' ');
        string? initialResponse = parts.Length > 2 ? parts[2] : null;

        if (initialResponse is null)
        {
            await WriteAsync(stream, "334 ");
            initialResponse = await reader.ReadLineAsync();
        }

        // SASL PLAIN: [NUL]usuario[NUL]contraseña.
        string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(initialResponse ?? ""));
        string[] credentials = decoded.Split((char)0);

        bool valid = credentials.Length == 3 &&
            credentials[1] == _username &&
            credentials[2] == _password;

        Authenticated = valid;

        await WriteAsync(
            stream,
            valid ? "235 2.7.0 Authentication successful" : "535 5.7.8 Credentials rejected");
    }

    private static async Task WriteAsync(NetworkStream stream, string line)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(line + "\r\n");
        await stream.WriteAsync(bytes);
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();

        try
        {
            await _serving;
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException or SocketException)
        {
            // Ya cerrado.
        }
    }
}
