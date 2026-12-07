using System.Diagnostics;
using System.Text.Json;

namespace OddSnap.Mac.Platform;

/// <summary>The helper's final answer: "ok", "cancelled" or "error", plus the fields it sent.</summary>
internal sealed class NativeResult
{
    private NativeResult(string status, JsonElement root)
    {
        Status = status;
        Root = root;
    }

    public string Status { get; }
    public JsonElement Root { get; }
    public bool Ok => Status == "ok";
    public bool Cancelled => Status == "cancelled";
    public string Error => String("error") ?? String("reason") ?? Status;

    public string? String(string name) =>
        Root.ValueKind == JsonValueKind.Object && Root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public double? Number(string name) =>
        Root.ValueKind == JsonValueKind.Object && Root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    public bool? Bool(string name) =>
        Root.ValueKind == JsonValueKind.Object && Root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    public IReadOnlyList<string> Strings(string name)
    {
        if (Root.ValueKind != JsonValueKind.Object || !Root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList();
    }

    /// Parses one line the helper printed. Lines that are not JSON objects return null.
    public static NativeResult? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{')
            return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement.Clone();
            var status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "error";
            return new NativeResult(status, root);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static NativeResult Failure(string message)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, string> { ["status"] = "error", ["error"] = message }));
        return new NativeResult("error", doc.RootElement.Clone());
    }
}

/// <summary>A running helper job: send it "stop" or "cancel", and await its result.</summary>
internal sealed class NativeJob
{
    private readonly Process _process;

    public NativeJob(Process process, Task<NativeResult> completion)
    {
        _process = process;
        Completion = completion;
    }

    public Task<NativeResult> Completion { get; }

    public void Send(string line)
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.StandardInput.WriteLine(line);
                _process.StandardInput.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
        }
    }
}

internal interface INativeHelper
{
    bool Available { get; }

    NativeJob Start(IReadOnlyList<string> arguments, Action<NativeResult>? onProgress = null);

    Task<NativeResult> RunAsync(IReadOnlyList<string> arguments, Action<NativeResult>? onProgress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Starts the Swift helper (Contents/MacOS/oddsnap-native) for one job. Its standard input stays
/// open for the whole job: that is the helper's lifeline, so if OddSnap goes away, the helper and
/// any overlay or recording it shows go with it.
/// </summary>
internal sealed class NativeHelper : INativeHelper
{
    public const string FileName = "oddsnap-native";

    private readonly string? _path;

    public NativeHelper(string? path = null) => _path = path ?? Locate();

    public bool Available => _path is not null;

    public static string? Locate()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, FileName);
        return File.Exists(candidate) ? candidate : null;
    }

    public NativeJob Start(IReadOnlyList<string> arguments, Action<NativeResult>? onProgress = null)
    {
        if (_path is null)
            return new NativeJob(Process.GetCurrentProcess(), Task.FromResult(NativeResult.Failure("The native helper is missing from this copy of OddSnap.")));

        var startInfo = new ProcessStartInfo(_path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("The native helper did not start.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return new NativeJob(Process.GetCurrentProcess(), Task.FromResult(NativeResult.Failure(ex.Message)));
        }

        var command = arguments.Count > 0 ? arguments[0] : "";
        var completion = Task.Run(async () =>
        {
            NativeResult? final = null;
            var errors = process.StandardError.ReadToEndAsync();
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                var parsed = NativeResult.Parse(line);
                if (parsed is null)
                    continue;
                if (parsed.Status == "progress")
                    onProgress?.Invoke(parsed);
                else
                    final = parsed;
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            var stderr = (await errors.ConfigureAwait(false)).Trim();
            process.Dispose();
            if (final is null)
                MacLog.Warn("native", $"{command} ended without a result. {stderr}");
            return final ?? NativeResult.Failure(string.IsNullOrWhiteSpace(stderr) ? "The native helper stopped unexpectedly." : stderr);
        });
        return new NativeJob(process, completion);
    }

    public async Task<NativeResult> RunAsync(IReadOnlyList<string> arguments, Action<NativeResult>? onProgress = null, CancellationToken cancellationToken = default)
    {
        var job = Start(arguments, onProgress);
        using var registration = cancellationToken.Register(() => job.Send("cancel"));
        return await job.Completion.ConfigureAwait(false);
    }
}
