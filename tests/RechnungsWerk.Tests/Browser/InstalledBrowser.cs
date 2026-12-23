using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RechnungsWerk.Tests.Browser;

/// <summary>
/// Bedient den installierten Chrome oder Edge über dessen DevTools-Protokoll: Seiten öffnen, Felder über ihre Beschriftung
/// ausfüllen, Knöpfe über ihren Text drücken, warten. Mehr braucht der Durchlauf nicht, und dafür genügt, was .NET mitbringt –
/// ohne weiteres Paket und ohne den Download eines eigenen Browsers.
/// </summary>
internal sealed class InstalledBrowser : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static readonly string[] Programs =
    [
        "/usr/bin/google-chrome",
        "/usr/bin/microsoft-edge",
        "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
    ];

    /// <summary>Hilfen in jeder Seite. Ein Feld heißt wie seine Beschriftung; mit „[“ beginnt ein CSS-Selektor.</summary>
    private const string Helpers = """
        window.probe = {
            shown: e => e.getClientRects().length > 0,
            name: e => {
                const label = e.closest('label');
                return (e.getAttribute('aria-label') || (label?.querySelector('.field-label, .line-label') || label)?.textContent || '').trim();
            },
            field: label => label.startsWith('[') ? document.querySelector(label)
                : [...document.querySelectorAll('input, select, textarea')].find(e => probe.shown(e) && probe.name(e) === label),
            button: text => [...document.querySelectorAll('main button, main a')].find(e =>
                probe.shown(e) && e.textContent.trim() === text && !e.disabled && e.getAttribute('aria-disabled') !== 'true'),
            fill: (label, value) => {
                const field = probe.field(label);
                if (!field) return false;
                const option = field.options && [...field.options].find(o => o.textContent.trim() === value);
                if (field.options && !option) return false;
                field.value = option ? option.value : value;
                field.dispatchEvent(new Event('input', { bubbles: true }));
                field.dispatchEvent(new Event('change', { bubbles: true }));
                field.dispatchEvent(new FocusEvent('focusout', { bubbles: true }));
                return true;
            },
            click: text => { const button = probe.button(text); button?.click(); return !!button; },
            load: async text => {
                const bytes = new Uint8Array(await (await fetch(probe.button(text).href)).arrayBuffer());
                let binary = '';
                for (const byte of bytes) binary += String.fromCharCode(byte);
                return btoa(binary);
            },
        };
        // Die Seite „Einrichten“ kommt fertig vom Server; sobald die Verbindung steht, ersetzt Blazor ihr Formular.
        document.addEventListener('DOMContentLoaded', () => probe.delivered = document.querySelector('main form'));
        """;

    private readonly Uri address;
    private readonly Process process;
    private readonly string profile;
    private readonly ClientWebSocket socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    private readonly ConcurrentQueue<string> problems = new();
    private readonly CancellationTokenSource stop = new();
    private Task receiving = Task.CompletedTask;
    private int lastId;

    private InstalledBrowser(Uri address, Process process, string profile)
    {
        this.address = address;
        this.process = process;
        this.profile = profile;
    }

    /// <summary>Fehler aus der Konsole des Browsers, auch nicht gefundene Dateien.</summary>
    public IReadOnlyCollection<string> Problems => problems;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<InstalledBrowser> StartAsync(string address)
    {
        var program = Programs.FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("Hier ist weder Chrome noch Edge installiert.");
        var profile = Directory.CreateTempSubdirectory("rechnungswerk-browser-").FullName;
        var process = Process.Start(new ProcessStartInfo(program,
        [
            "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--lang=de-DE",
            "--window-size=1280,900",
            // Hinter dem Proxy aus dem README hat das Programm ein Zertifikat, das nur dieser Rechner ausgestellt hat.
            "--ignore-certificate-errors", "about:blank",
        ])) ?? throw new InvalidOperationException($"{program} ist nicht gestartet.");
        var browser = new InstalledBrowser(new Uri(address), process, profile);
        try
        {
            await browser.ConnectAsync();
            return browser;
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
    }

    /// <summary>Öffnet eine Seite und wartet, bis ihre Überschrift steht.</summary>
    public async Task OpenAsync(string path)
    {
        await SendAsync("Page.navigate", new JsonObject { ["url"] = new Uri(address, path).ToString() });
        await WaitForAsync($"location.pathname === {Text(path)} && document.querySelector('main h1') && window.Blazor", $"die Seite {path}");
    }

    public Task FillAsync(string label, string value) =>
        WaitForAsync($"probe.fill({Text(label)}, {Text(value)})", $"das Feld „{label}“ für „{value}“");

    public Task ClickAsync(string text) => WaitForAsync($"probe.click({Text(text)})", $"den Knopf „{text}“");

    public Task WaitForTextAsync(string text) => WaitForAsync($"document.querySelector('main')?.innerText.includes({Text(text)})", $"den Text „{text}“");

    /// <summary>Wartet auf einer vom Server fertig gelieferten Seite, bis sie auf Eingaben reagiert. Was man vorher einträgt, geht verloren.</summary>
    public Task WaitForConnectionAsync() =>
        WaitForAsync("probe.delivered !== document.querySelector('main form')", "die Verbindung zum Programm");

    public Task WaitForPathAsync(string pattern) => WaitForAsync($"/{pattern}/.test(location.pathname)", $"die Adresse {pattern}");

    public async Task<string> PathAsync() => (await EvaluateAsync("location.pathname")).GetString() ?? "";

    /// <summary>Holt, was hinter einem Verweis steht, mit der Anmeldung dieser Sitzung.</summary>
    public async Task<byte[]> LoadAsync(string linkText)
    {
        await WaitForAsync($"probe.button({Text(linkText)})?.href", $"den Verweis „{linkText}“");
        return Convert.FromBase64String((await EvaluateAsync($"probe.load({Text(linkText)})")).GetString()!);
    }

    public async Task ChooseFileAsync(string selector, string file)
    {
        // Das Feld steht einen Augenblick früher da, als Blazor auf eine gewählte Datei achtet. Diese Angabe setzt es dabei.
        await WaitForAsync($"'_blazorInputFileNextFileId' in document.querySelector({Text(selector)})", $"die Ablage {selector}");
        var input = await SendAsync("Runtime.evaluate", new JsonObject { ["expression"] = $"document.querySelector({Text(selector)})" });
        await SendAsync("DOM.setFileInputFiles", new JsonObject
        {
            ["objectId"] = input.GetProperty("result").GetProperty("objectId").GetString(),
            ["files"] = new JsonArray(file),
        });
    }

    /// <summary>Wartet, bis der Ausdruck in der Seite etwas anderes als „falsch“ ergibt.</summary>
    public async Task WaitForAsync(string expression, string what)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < Patience)
        {
            try
            {
                if ((await EvaluateAsync($"!!({expression})")).ValueKind == JsonValueKind.True)
                {
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // Die Seite wechselt gerade; auf der nächsten steht wieder alles bereit.
            }

            await Task.Delay(100, Ct);
        }

        var page = await EvaluateAsync("location.href + '\\n' + (document.querySelector('main') || document.body).innerText.slice(0, 1500)");
        throw new TimeoutException($"Vergeblich gewartet auf {what}.\n{page.GetString()}\n{string.Join('\n', problems)}");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await SendAsync("Browser.close", []).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or WebSocketException or OperationCanceledException)
        {
            // Dann eben hart, gleich darunter.
        }

        await stop.CancelAsync();
        await receiving;
        if (!process.WaitForExit(TimeSpan.FromSeconds(5)))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }

        process.Dispose();
        socket.Dispose();
        stop.Dispose();
        try
        {
            Directory.Delete(profile, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ein Hilfsprozess des Browsers räumt noch auf; der Ordner liegt im Temp-Verzeichnis.
        }
    }

    private static string Text(string value) => JsonSerializer.Serialize(value);

    private async Task ConnectAsync()
    {
        // Den freien Port, den sich der Browser gesucht hat, schreibt er in sein Profil.
        var portFile = Path.Combine(profile, "DevToolsActivePort");
        var watch = Stopwatch.StartNew();
        string[] lines;
        while ((lines = File.Exists(portFile) ? await File.ReadAllLinesAsync(portFile, Ct) : []).Length < 2)
        {
            if (watch.Elapsed > Patience || process.HasExited)
            {
                throw new InvalidOperationException("Der Browser ist nicht bereit geworden.");
            }

            await Task.Delay(100, Ct);
        }

        using var http = new HttpClient();
        var targets = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{int.Parse(lines[0], CultureInfo.InvariantCulture)}/json/list", Ct))!.AsArray();
        var page = targets.First(t => (string?)t!["type"] == "page")!;
        await socket.ConnectAsync(new Uri((string)page["webSocketDebuggerUrl"]!), Ct);
        receiving = ReceiveAsync();
        foreach (var domain in new[] { "Page.enable", "Runtime.enable", "Log.enable" })
        {
            await SendAsync(domain, []);
        }

        await SendAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = Helpers });
    }

    private async Task<JsonElement> EvaluateAsync(string expression)
    {
        var answer = await SendAsync("Runtime.evaluate", new JsonObject
        {
            ["expression"] = expression,
            ["awaitPromise"] = true,
            ["returnByValue"] = true,
        });
        return answer.TryGetProperty("exceptionDetails", out var details)
            ? throw new InvalidOperationException(details.GetProperty("exception").GetProperty("description").GetString())
            : answer.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    private async Task<JsonElement> SendAsync(string method, JsonObject parameters)
    {
        var id = Interlocked.Increment(ref lastId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = answer;
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters };
        await socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, endOfMessage: true, Ct);
        return await answer.Task.WaitAsync(Patience, Ct);
    }

    private async Task ReceiveAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                var part = await socket.ReceiveAsync(buffer.AsMemory(), stop.Token);
                message.Write(buffer, 0, part.Count);
                if (part.EndOfMessage)
                {
                    Handle(message.ToArray());
                    message.SetLength(0);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or JsonException)
        {
            // Der Browser ist zu. Wer noch auf eine Antwort wartet, bekommt keine mehr.
            foreach (var waiting in pending.Values)
            {
                waiting.TrySetException(new InvalidOperationException("Die Verbindung zum Browser ist beendet.", ex));
            }
        }
    }

    private void Handle(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        var message = document.RootElement;
        if (message.TryGetProperty("id", out var id))
        {
            if (pending.TryRemove(id.GetInt32(), out var waiting))
            {
                if (message.TryGetProperty("error", out var error))
                {
                    waiting.TrySetException(new InvalidOperationException(error.GetProperty("message").GetString()));
                }
                else
                {
                    waiting.TrySetResult(message.GetProperty("result").Clone());
                }
            }

            return;
        }

        var details = message.GetProperty("params");
        switch (message.GetProperty("method").GetString())
        {
            case "Runtime.exceptionThrown":
                problems.Enqueue(details.GetProperty("exceptionDetails").ToString());
                break;
            case "Runtime.consoleAPICalled" when details.GetProperty("type").GetString() == "error":
                problems.Enqueue(details.GetProperty("args").ToString());
                break;
            case "Log.entryAdded" when details.GetProperty("entry").GetProperty("level").GetString() == "error":
                problems.Enqueue(details.GetProperty("entry").ToString());
                break;
        }
    }
}
