using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Bindex.Pipeline.Tests.Alerts;

/// <summary>One message as the fake server received it.</summary>
internal sealed record ReceivedMail(string From, IReadOnlyList<string> To, string Data, string? AuthPlain);

/// <summary>
/// A minimal SMTP server on the loopback interface: enough of the protocol for a client to sign in with AUTH PLAIN
/// and send a message. No TLS, so clients must use security "none". Can be told to refuse recipients.
/// </summary>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;

    public FakeSmtpServer(bool refuseRecipients = false)
    {
        RefuseRecipients = refuseRecipients;
        listener.Start();
        loop = Task.Run(AcceptAsync);
    }

    public bool RefuseRecipients { get; }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public List<ReceivedMail> Messages { get; } = [];

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            using (client)
            {
                try
                {
                    await ServeAsync(client.GetStream());
                }
                catch (IOException)
                {
                    // The client hung up.
                }
            }
        }
    }

    private async Task ServeAsync(NetworkStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 fake.smtp.test ready");
        string? from = null;
        string? auth = null;
        var to = new List<string>();
        while (await reader.ReadLineAsync(stop.Token) is { } line)
        {
            var verb = line.Split(' ', 2)[0].ToUpperInvariant();
            switch (verb)
            {
                case "EHLO":
                    await writer.WriteLineAsync("250-fake.smtp.test");
                    await writer.WriteLineAsync("250-AUTH PLAIN");
                    await writer.WriteLineAsync("250 8BITMIME");
                    break;
                case "HELO":
                    await writer.WriteLineAsync("250 fake.smtp.test");
                    break;
                case "AUTH":
                    var parts = line.Split(' ');
                    auth = parts.Length > 2 ? parts[2] : null;
                    if (auth is null)
                    {
                        await writer.WriteLineAsync("334 ");
                        auth = await reader.ReadLineAsync(stop.Token);
                    }

                    await writer.WriteLineAsync("235 2.7.0 Authentication successful");
                    break;
                case "MAIL":
                    from = Address(line);
                    await writer.WriteLineAsync("250 OK");
                    break;
                case "RCPT":
                    if (RefuseRecipients)
                    {
                        await writer.WriteLineAsync("550 5.1.1 Mailbox unavailable");
                    }
                    else
                    {
                        to.Add(Address(line));
                        await writer.WriteLineAsync("250 OK");
                    }

                    break;
                case "DATA":
                    await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync(stop.Token) is { } dataLine && dataLine != ".")
                    {
                        data.AppendLine(dataLine);
                    }

                    lock (Messages)
                    {
                        Messages.Add(new ReceivedMail(from ?? string.Empty, [.. to], data.ToString(), auth is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(auth))));
                    }

                    to.Clear();
                    await writer.WriteLineAsync("250 OK queued");
                    break;
                case "RSET":
                case "NOOP":
                    await writer.WriteLineAsync("250 OK");
                    break;
                case "QUIT":
                    await writer.WriteLineAsync("221 Bye");
                    return;
                default:
                    await writer.WriteLineAsync("502 Command not implemented");
                    break;
            }
        }
    }

    private static string Address(string line)
    {
        var start = line.IndexOf('<', StringComparison.Ordinal);
        var end = line.IndexOf('>', StringComparison.Ordinal);
        return start >= 0 && end > start ? line[(start + 1)..end] : string.Empty;
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        try
        {
            await loop;
        }
        catch (OperationCanceledException)
        {
        }

        stop.Dispose();
    }
}
