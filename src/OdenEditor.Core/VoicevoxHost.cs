using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace OdenEditor.Core;

public sealed record VoicevoxConnection(VoiceCatalog Catalog, bool StartedByEditor);

public sealed class VoicevoxLaunchException(string message, Exception? cause = null)
    : InvalidOperationException(message, cause);

public sealed class VoicevoxHost(HttpClient client) : IDisposable
{
    private Process? process;
    private int processPort;
    private string? processExecutable;

    public async Task<VoicevoxConnection> ConnectAsync(int port, string? executable, Action starting, CancellationToken cancel)
    {
        if (process is not null && (process.HasExited || processPort != port ||
            executable is not null && !string.Equals(executable, processExecutable, StringComparison.OrdinalIgnoreCase)))
            Stop();

        var engine = new Voicevox(client, port);
        try
        {
            var catalog = await ProbeAsync(engine, cancel);
            return new(catalog, process is { HasExited: false });
        }
        catch (HttpRequestException ex) when (executable is not null &&
            ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            // Launch only when there is no listener. A different service on the port must be left alone.
        }

        cancel.ThrowIfCancellationRequested();
        starting();
        cancel.ThrowIfCancellationRequested();
        if (process is null) Start(executable!, port);
        try
        {
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            startup.CancelAfter(TimeSpan.FromSeconds(60));
            while (true)
            {
                startup.Token.ThrowIfCancellationRequested();
                if (process!.HasExited)
                    throw new VoicevoxLaunchException($"VOICEVOX Engine が起動途中で終了しました（終了コード {process.ExitCode}）。run.exe と配布ファイルが同じ場所にあるか確認してください。");

                try
                {
                    var catalog = await ProbeAsync(engine, startup.Token);
                    return new(catalog, !process.HasExited);
                }
                catch (HttpRequestException ex) when (ex.StatusCode is null or HttpStatusCode.ServiceUnavailable)
                {
                    // A new process may take time before the API starts accepting requests.
                }
                catch (OperationCanceledException) when (!startup.IsCancellationRequested) { }
                await Task.Delay(TimeSpan.FromMilliseconds(500), startup.Token);
            }
        }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
        {
            Stop();
            throw new VoicevoxLaunchException("VOICEVOX Engine が60秒以内に応答しませんでした。「更新」で再試行できます。", ex);
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private static async Task<VoiceCatalog> ProbeAsync(Voicevox engine, CancellationToken cancel)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        probe.CancelAfter(TimeSpan.FromSeconds(8));
        return await engine.RefreshAsync(probe.Token);
    }

    private void Start(string executable, int port)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new VoicevoxLaunchException("登録した VOICEVOX Engine が見つかりません。「エンジンを選ぶ」で run.exe を選択してください。");

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        start.ArgumentList.Add("--host");
        start.ArgumentList.Add("127.0.0.1");
        start.ArgumentList.Add("--port");
        start.ArgumentList.Add(Editing.Number(port));
        try
        {
            process = Process.Start(start) ?? throw new VoicevoxLaunchException("VOICEVOX Engine を起動できませんでした。");
            processPort = port;
            processExecutable = executable;
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
        {
            throw new VoicevoxLaunchException($"VOICEVOX Engine を起動できませんでした。{ex.Message}", ex);
        }
    }

    public void Dispose() => Stop();

    private void Stop()
    {
        if (process is null) return;
        if (!process.HasExited)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (!process.WaitForExit(3000))
                throw new VoicevoxLaunchException("このアプリが起動した VOICEVOX Engine の終了を確認できませんでした。");
        }
        process.Dispose();
        process = null;
        processExecutable = null;
    }
}
