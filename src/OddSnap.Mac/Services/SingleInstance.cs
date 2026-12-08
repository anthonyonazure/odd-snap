using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace OddSnap.Mac.Services;

/// <summary>
/// Keeps one OddSnap running. A second launch hands its arguments to the first over a Unix
/// socket in the user's cache folder (only the user can reach it) and quits, so there is never a
/// second menu bar icon or a second claim on the same shortcuts.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly string _socketPath;
    private Socket? _listener;
    private CancellationTokenSource? _cts;

    public SingleInstance(string socketPath) => _socketPath = socketPath;

    /// <summary>True when another copy is running and took the arguments.</summary>
    public bool TryForward(IReadOnlyList<string> args)
    {
        if (!File.Exists(_socketPath))
            return false;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(_socketPath));
            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args) + "\n");
            socket.Send(payload);
            return true;
        }
        catch (SocketException)
        {
            // Nobody is listening: a stale socket from a copy that crashed.
            return false;
        }
    }

    public void Listen(Action<string[]> onArguments)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_socketPath)!);
        if (File.Exists(_socketPath))
            File.Delete(_socketPath);

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
        File.SetUnixFileMode(_socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        _listener.Listen(4);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var listener = _listener;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptAsync(token).ConfigureAwait(false);
                    using var stream = new NetworkStream(client);
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    var args = string.IsNullOrWhiteSpace(line) ? [] : JsonSerializer.Deserialize<string[]>(line) ?? [];
                    onArguments(args);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is SocketException or IOException or JsonException)
                {
                    MacLog.Warn("single-instance", ex.Message);
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _listener?.Dispose();
        try
        {
            if (File.Exists(_socketPath))
                File.Delete(_socketPath);
        }
        catch (IOException)
        {
        }
    }
}
