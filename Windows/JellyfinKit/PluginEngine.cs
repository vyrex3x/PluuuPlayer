using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jint;

namespace PluuuPlayer.JellyfinKit;

/// <summary>Führt das Skript eines Plugins aus, abgeschottet von Dateien, App und Anmeldung. Es kann nur rechnen und im Netz fragen.</summary>
/// <param name="ask">Nach welchem Titel gesucht wird, als JSON.</param>
/// <param name="mayGoHome">Ob es Adressen im Heimnetz fragen darf. Nur, wenn es selbst von dort kommt.</param>
public interface IPluginEngine
{
    Task<JsonArray> Run(string code, string ask, bool mayGoHome, CancellationToken cancel);
}

public sealed class JintEngine(HttpMessageHandler? handler = null) : IPluginEngine
{
    private const int BodyLimit = 12_000_000;
    private const string Browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";

    // Ohne gemeinsame Cookies: Kein Plugin sieht, was ein anderes angefangen hat. Weiterleitungen folgt die App selbst, um jede Adresse zu prüfen.
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8),
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly Lazy<Prepared<Acornima.Ast.Script>> Runtime = new(() =>
    {
        using var stream = typeof(JintEngine).Assembly.GetManifestResourceStream("plugin-laufzeit.js")!;
        using var reader = new StreamReader(stream);
        return Engine.PrepareScript(reader.ReadToEnd());
    });

    public Task<JsonArray> Run(string code, string ask, bool mayGoHome, CancellationToken cancel)
    {
        var result = new TaskCompletionSource<JsonArray>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Ruft sich ein Skript endlos selbst auf, endete auf einem gewöhnlichen Thread die ganze App. Hier greift vorher die Grenze für die Tiefe.
        new Thread(() =>
        {
            try { result.SetResult(Work(code, ask, mayGoHome, cancel)); }
            catch (OperationCanceledException) { result.SetCanceled(cancel); }
            catch (Exception error) { result.SetException(error is AddonException ? error : new AddonException(error.Message)); }
        }, 64 * 1024 * 1024) { IsBackground = true, Name = "Plugin" }.Start();
        return result.Task;
    }

    private JsonArray Work(string code, string ask, bool mayGoHome, CancellationToken cancel)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var mail = new BlockingCollection<(string Kind, double Id, string Text)>();
        // Nach dem Ende kann noch eine Antwort eintreffen, die niemand mehr will.
        void Post(string kind, double id, string text) { try { mail.Add((kind, id, text)); } catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { } }
        string? found = null, failure = null;
        var requests = 0;
        try
        {
            using var engine = new Engine(options => options.CancellationToken(life.Token).LimitRecursion(1000).RegexTimeoutInterval(TimeSpan.FromSeconds(3)));
            engine.SetValue("__host", new Action<string, double, string>((kind, id, text) =>
            {
                switch (kind)
                {
                    case "fetch" when ++requests > 200: Post("fetchfail", id, "Zu viele Anfragen"); break;
                    case "fetch":
                        _ = Task.Run(async () =>
                        {
                            try { Post("fetch", id, await Fetch(text, mayGoHome, life.Token)); }
                            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or UriFormatException or FormatException or IOException) { Post("fetchfail", id, error.GetType().Name); }
                        }, CancellationToken.None);
                        break;
                    case "timer": _ = Task.Delay(int.TryParse(text, out var pause) ? Math.Min(pause, 60_000) : 0, life.Token).ContinueWith(task => { if (!task.IsCanceled) Post("timer", id, ""); }, TaskScheduler.Default); break;
                    case "done": found = text; break;
                    case "fail": failure = text; break;
                }
            }));
            engine.Execute(Runtime.Value);
            engine.Invoke("__run", code, ask);
            // Fertige Versprechen arbeitet Jint nur auf Zuruf ab.
            engine.Advanced.ProcessTasks();
            while (found is null && failure is null)
            {
                var (kind, id, text) = mail.Take(life.Token);
                engine.Invoke("__deliver", kind, id, text);
                engine.Advanced.ProcessTasks();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or Jint.Runtime.ExecutionCanceledException) { throw new OperationCanceledException(); }
        // Fremder Code: Was auch immer schiefgeht, die App läuft weiter.
        catch (Exception error) { failure = error.Message; }
        finally { life.Cancel(); }
        return found is null ? throw new AddonException(failure ?? "Das Plugin hat nichts geliefert.") : JsonNode.Parse(found) as JsonArray ?? [];
    }

    private async Task<string> Fetch(string text, bool mayGoHome, CancellationToken cancel)
    {
        var ask = JsonNode.Parse(text)!;
        var (url, method, follows) = (new Uri(ask.Text("url") ?? ""), ask.Text("method") ?? "GET", ask.Flag("follows"));
        byte[]? body = ask["text"]?.GetValue<string>() is { } words ? Encoding.UTF8.GetBytes(words) : ask.Text("data") is { } data ? Convert.FromBase64String(data) : null;
        for (var hop = 0; ; hop++)
        {
            if (url.Scheme is not ("http" or "https") || !mayGoHome && AddonLibrary.IsNear(url.Host)) throw new HttpRequestException("Diese Adresse ist für Plugins gesperrt.");
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            if (body is not null && method is not ("GET" or "HEAD")) request.Content = new ByteArrayContent(body);
            var hasAgent = false;
            foreach (var (name, value) in ask["headers"] as JsonObject ?? [])
            {
                if (value.AsText() is not { } said || said.Any(char.IsControl) || name.ToLowerInvariant() is "host" or "content-length" or "accept-encoding" or "connection") continue;
                hasAgent |= name.Equals("user-agent", StringComparison.OrdinalIgnoreCase);
                // Nach einem Sprung zu einem anderen Rechner gehen Zugangsdaten nicht mit.
                if (hop > 0 && name.ToLowerInvariant() is "authorization" or "cookie" && url.Host != new Uri(ask.Text("url")!).Host) continue;
                if (name.StartsWith("content-", StringComparison.OrdinalIgnoreCase)) request.Content?.Headers.TryAddWithoutValidation(name, said);
                else request.Headers.TryAddWithoutValidation(name, said);
            }
            if (!hasAgent) request.Headers.TryAddWithoutValidation("User-Agent", Browser);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (follows && hop < 10 && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                url = next.IsAbsoluteUri ? next : new Uri(url, next);
                if ((int)response.StatusCode == 303 || (int)response.StatusCode < 303 && method == "POST") (method, body) = ("GET", null);
                continue;
            }
            var raw = await Read(response.Content, cancel);
            var kind = response.Content.Headers.ContentType?.MediaType ?? "";
            var isText = kind.Length == 0 || kind.StartsWith("text/", StringComparison.Ordinal) || new[] { "json", "xml", "javascript", "urlencoded", "mpegurl" }.Any(kind.Contains);
            JsonObject headers = [];
            foreach (var (name, values) in response.Headers.Concat(response.Content.Headers)) headers[name.ToLowerInvariant()] = string.Join(", ", values);
            return new JsonObject
            {
                ["status"] = (int)response.StatusCode, ["statusText"] = response.ReasonPhrase, ["url"] = url.AbsoluteUri, ["redirected"] = hop > 0, ["headers"] = headers,
                ["cookies"] = new JsonArray(response.Headers.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies.Select(cookie => (JsonNode)cookie)] : []),
                [isText ? "text" : "data"] = isText ? CharsetOf(response.Content.Headers.ContentType?.CharSet).GetString(raw) : Convert.ToBase64String(raw),
            }.ToJsonString();
        }
    }

    private static Encoding CharsetOf(string? name)
    {
        try { return string.IsNullOrEmpty(name) ? Encoding.UTF8 : Encoding.GetEncoding(name.Trim('"')); }
        catch (ArgumentException) { return Encoding.UTF8; }
    }

    private static async Task<byte[]> Read(HttpContent content, CancellationToken cancel)
    {
        await using var stream = await content.ReadAsStreamAsync(cancel);
        using var store = new MemoryStream();
        var part = new byte[65536];
        for (int count; (count = await stream.ReadAsync(part, cancel)) > 0;)
        {
            store.Write(part, 0, count);
            // Ein Film statt einer Seite. Niemand braucht ihn im Arbeitsspeicher.
            if (store.Length > BodyLimit) throw new IOException("Zu groß");
        }
        return store.ToArray();
    }
}
