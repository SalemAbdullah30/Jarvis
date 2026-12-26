using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Schedule;

namespace Jarvis.Server;

/// <summary>"jarvis connect google" and "jarvis connect canvas": the only way his sign-ins get in. What's secret is typed or pasted unseen, and goes nowhere but Google and the service.</summary>
internal static class ConnectCli
{
    public static async Task<int> RunAsync(string[] args, Func<JsonObject, Task<JsonNode>> post)
    {
        switch (args.FirstOrDefault())
        {
            case "google": return await GoogleAsync(post);
            case "canvas":
                Console.WriteLine("In Canvas (in your browser): Calendar > \"Calendar Feed\" at the bottom right > copy the link.\nIt only lets JARVIS read your deadlines. Whoever has it can read them too, so don't put it in a chat.\n");
                Console.Write("Paste the link here (it isn't shown), then Enter: ");
                var link = ReadHidden();
                return Tell(await post(new JsonObject { ["kind"] = "canvas", ["link"] = link }), "Canvas is connected. Try: jarvis ask \"what assignments are due this week?\"");
            default:
                Console.WriteLine("jarvis connect google CLIENT-FILE     read-only Gmail and Google Calendar (docs/GOOGLE_SETUP.md)\njarvis connect canvas                 read-only Canvas deadlines, from its calendar feed\njarvis disconnect google | canvas     erases the sign-in");
                return 2;
        }
    }

    public static int Tell(JsonNode answer, string good)
    {
        var problem = answer["problem"]?.ToString() ?? answer["error"]?.ToString();
        Console.WriteLine(string.IsNullOrEmpty(problem) ? good : $"Not connected: {problem}");
        return string.IsNullOrEmpty(problem) ? 0 : 1;
    }

    private static string ReadHidden()
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var text = new StringBuilder();
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } k)
            if (k.Key == ConsoleKey.Backspace) { if (text.Length > 0) text.Length--; }
            else if (!char.IsControl(k.KeyChar)) text.Append(k.KeyChar);
        Console.WriteLine();
        return text.ToString();
    }

    /// <summary>The client file comes on standard input: it's in his own folder, where the service's account can't look.</summary>
    private static async Task<int> GoogleAsync(Func<JsonObject, Task<JsonNode>> post)
    {
        if (!Console.IsInputRedirected || GoogleApi.ParseClient(await Console.In.ReadToEndAsync()) is not { } client)
        {
            Console.WriteLine("Give me the client file from Google (docs/GOOGLE_SETUP.md, steps 1 to 4), for example:\n  jarvis connect google ~/Downloads/client_secret_….json");
            return 2;
        }
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var (verifier, challenge) = GoogleApi.Pkce();
        var state = GoogleApi.State();
        Console.WriteLine($"""

            Open this address in a browser and allow the two read-only permissions:

            {GoogleApi.AuthUrl(client.Id, redirect, challenge, state)}

            In Firefox on this server, that's all: I notice when it's done.
            On another device, the last page won't load. That's expected: copy its whole address (it begins with {redirect}),
            paste it here and press Enter. Good for 10 minutes.

            """);
        using var wait = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var pasted = Task.Run(async () =>
        {
            try
            {
                using var tty = new StreamReader("/dev/tty");
                while (await tty.ReadLineAsync(wait.Token) is { } line)
                    if (Uri.TryCreate(line.Trim(), UriKind.Absolute, out var u) && GoogleApi.ParseRedirect($"GET {u.PathAndQuery} HTTP/1.1") is { Code: not null } got) return got;
                    else if (line.Trim().Length > 0) Console.WriteLine("That isn't the address of the last page.");
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException) { }
            await Task.Delay(Timeout.Infinite, wait.Token);
            return default;
        });
        try
        {
            var (code, given, error) = await await Task.WhenAny(pasted, BrowserAsync(listener, wait.Token));
            if (error is not null || code is null || given != state) { Console.WriteLine(error is not null ? $"Google said: {error}." : "That answer doesn't belong to this sign-in. Start again."); return 1; }
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var reply = await http.PostAsync(GoogleApi.TokenUrl, new FormUrlEncodedContent(GoogleApi.CodeForm(client, code, redirect, verifier)));
            var token = GoogleApi.ParseToken(await reply.Content.ReadAsStringAsync());
            if (token.Refresh is null) { Console.WriteLine($"Google didn't give a sign-in: {token.Error ?? "no reason given"}."); return 1; }
            return Tell(await post(new JsonObject { ["kind"] = "google", ["id"] = client.Id, ["secret"] = client.Secret, ["refresh"] = token.Refresh }), "Google is connected, read only. Try: jarvis ask \"any important emails?\"");
        }
        catch (OperationCanceledException) { Console.WriteLine("Ten minutes are over. Start again when you're ready."); return 1; }
        catch (HttpRequestException) { Console.WriteLine("Google didn't answer. Try again in a moment."); return 1; }
        finally { await wait.CancelAsync(); }
    }

    private static async Task<(string? Code, string? State, string? Error)> BrowserAsync(TcpListener listener, CancellationToken ct)
    {
        while (true)
        {
            using var tcp = await listener.AcceptTcpClientAsync(ct);
            await using var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
            soon.CancelAfter(TimeSpan.FromSeconds(5));
            string line;
            try { line = await reader.ReadLineAsync(soon.Token) ?? ""; }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { continue; }
            var got = GoogleApi.ParseRedirect(line);
            var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>JARVIS</title><p style=\"font:18px system-ui;padding:40px\">{(got.Code is null ? "JARVIS didn't get access." : "Done. You can close this tab; the terminal says the rest.")}");
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), ct);
            await stream.WriteAsync(body, ct);
            if (got.Code is not null || got.Error is not null) return got;
        }
    }
}
