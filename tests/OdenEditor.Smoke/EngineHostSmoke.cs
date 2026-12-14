using System.Net;
using System.Net.Sockets;
using System.Text;
using OdenEditor.Core;

internal static class EngineHostSmoke
{
    public static async Task CheckAsync()
    {
        string appHost = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "OdenEditor.Smoke.exe" : "OdenEditor.Smoke");
        int port = FreePort();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var owner = new VoicevoxHost(client);
        int starts = 0;
        var launched = await owner.ConnectAsync(port, appHost, () => starts++, timeout.Token);
        Check(launched is { StartedByEditor: true, Catalog.Speakers.Count: 1 } && starts == 1,
            "停止中のエンジンを起動して準備完了を待つ");

        var second = await owner.ConnectAsync(port, appHost, () => starts++, timeout.Token);
        Check(second.StartedByEditor && starts == 1, "同じエンジンを重複起動しない");

        using (var guest = new VoicevoxHost(client))
        {
            string missing = Path.Combine(AppContext.BaseDirectory, "missing-engine.exe");
            var attached = await guest.ConnectAsync(port, missing, () => starts++, timeout.Token);
            Check(!attached.StartedByEditor && starts == 1, "起動済みの外部エンジンを優先する");
        }
        var catalog = await new Voicevox(client, port).RefreshAsync(timeout.Token);
        Check(catalog.Speakers.Count == 1, "外部エンジンを接続側の終了時に停止しない");

        owner.Dispose();
        bool stopped = false;
        try { await new Voicevox(client, port).RefreshAsync(timeout.Token); }
        catch (HttpRequestException) { stopped = true; }
        Check(stopped, "自分で起動したエンジンを終了時に停止する");

        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        int occupiedPort = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            using var connection = await occupied.AcceptTcpClientAsync(timeout.Token);
            await ReplyAsync(connection, "404 Not Found", "{}");
        }, timeout.Token);
        bool conflict = false;
        using var conflictingHost = new VoicevoxHost(client);
        try { await conflictingHost.ConnectAsync(occupiedPort, appHost, () => starts++, timeout.Token); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { conflict = true; }
        await serve;
        Check(conflict && starts == 1, "別のサービスが使うポートでエンジンを起動しない");
    }

    public static async Task RunServerAsync(string host, int port)
    {
        using var server = new TcpListener(IPAddress.Parse(host), port);
        server.Start();
        while (true)
        {
            using var connection = await server.AcceptTcpClientAsync();
            await ReplyAsync(connection, "200 OK");
        }
    }

    private static async Task ReplyAsync(TcpClient connection, string status, string? body = null)
    {
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string? request = await reader.ReadLineAsync();
        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
        body ??= request?.StartsWith("GET /version ", StringComparison.Ordinal) == true
            ? "\"0.26.2\"" : """[{"name":"試験用","styles":[{"id":1,"name":"通常","type":"streaming_talk"}]}]""";
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(bytes);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine($"PASS · {label}");
    }
}
