using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UsageMonitor;

/// <summary>
/// Gemini (web and app) usage. Google has no command for it, so a hidden browser opens the usage page and its visible text is
/// read for two percentages and two times: the same way, folder and files as the 3D office (limits/sources/gemini-web.js there),
/// so one sign-in serves both and only one of them asks. The folder belongs to this app, never the everyday profile. The page
/// text can hold names and mail subjects: never kept, shown or logged. Only the browser started here is ended.
/// </summary>
internal sealed class GeminiWeb(string? root = null)
{
    internal static readonly GeminiWeb Shared = new();
    private static readonly TimeSpan Later = TimeSpan.FromMinutes(10); // signed out, or an unknown page
    /// <summary>
    /// 1 minute (the user's choice): use on the web or a phone leaves no file here, so nothing tells when to look. A number that changed
    /// in the last 5 minutes means "used" (maybe on the phone). Nobody at the computer: 5 minutes, to stay light.
    /// </summary>
    internal static TimeSpan Every(TimeSpan unchanged, bool gone) => TimeSpan.FromMinutes(gone && unchanged >= TimeSpan.FromMinutes(5) ? 5 : 1);
    private const string UsageUrl = "https://gemini.google.com/usage?hl=ko"; // one language for the words below
    private static readonly TimeSpan Load = TimeSpan.FromSeconds(25);
    private static readonly string[] Base = ["--no-first-run", "--no-default-browser-check", "--disable-sync", "--disable-background-mode", "--disable-features=msImplicitSignin", "--edge-skip-compat-layer-relaunch"];
    private static readonly string[] Hidden = ["--headless=new", "--remote-debugging-port=0", "--disable-extensions", "--disable-component-update", "--mute-audio", "--blink-settings=imagesEnabled=false", "--window-size=900,900"];
    private static readonly HttpClient Local = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) }; // 127.0.0.1 only

    private readonly string root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageMonitor");
    private string Profile => Path.Combine(root, "gemini-browser");
    private string Numbers => Path.Combine(root, "gemini-usage.json");
    private string Turn => Path.Combine(root, "gemini-usage.busy");
    private string Browser => Path.Combine(root, "gemini-browser.txt");
    /// <summary>The sign-in window, or a question of the 3D office.</summary>
    internal bool IsOpen => File.Exists(Path.Combine(Profile, "lockfile"));
    private bool SignedInOnce => File.Exists(Path.Combine(Profile, "Local State"));

    /// <summary>Hidden browser and page text; replaced in the checks.</summary>
    internal Func<string, CancellationToken, Task<(string Text, bool SignedOut, string? Account)>>? Page { get; init; }

    // ---------- which browser ----------

    private static bool Family(string file) => Regex.IsMatch(Path.GetFileName(file), @"^(chrome|msedge|brave|vivaldi|whale)\.exe$", RegexOptions.IgnoreCase);

    /// <summary>The program Windows opens web pages with, when it is one of the known Chromium browsers.</summary>
    private static string? DefaultBrowser()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (choice?.GetValue("ProgId") is not string id || !Regex.IsMatch(id, @"^[\w.-]+$")) return null;
            using var open = Registry.ClassesRoot.OpenSubKey(id + @"\shell\open\command");
            var match = Regex.Match(open?.GetValue(null) as string ?? "", "^\"?([a-z]:[^\"]*?\\.exe)", RegexOptions.IgnoreCase);
            return match.Success && Family(match.Groups[1].Value) ? match.Groups[1].Value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static IEnumerable<string> FindBrowsers()
    {
        var roots = new[] { "ProgramFiles(x86)", "ProgramFiles", "LOCALAPPDATA" }.Select(Environment.GetEnvironmentVariable).Where(folder => !string.IsNullOrEmpty(folder)).ToArray();
        var known = new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" }.SelectMany(file => roots.Select(folder => Path.Combine(folder!, file)));
        return new[] { DefaultBrowser() }.Concat(known).OfType<string>().Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The browser the folder was signed in with; null: none yet, or uninstalled.</summary>
    private string? OwnBrowser()
    {
        try { string file = File.ReadAllText(Browser).Trim(); return Family(file) && File.Exists(file) ? file : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---------- sign-in ----------

    /// <summary>Windows to try in turn; one ends when the user closes it. A used folder is opened only with its own browser.</summary>
    internal IReadOnlyList<(OfficialLogin.LoginCommand Command, Action Prepare)> LoginCommands(IEnumerable<string>? browsers = null)
    {
        if (IsOpen) return [];
        string? own = SignedInOnce ? OwnBrowser() : null;
        return (own is null ? browsers ?? FindBrowsers() : [own]).Select(file => (
            new OfficialLogin.LoginCommand(file, ["--user-data-dir=" + Profile, .. Base, "--new-window", UsageUrl], window: true),
            (Action)(() =>
            {
                if (own is not null) return;
                if (Directory.Exists(Profile)) Directory.Delete(Profile, true);
                Directory.CreateDirectory(root);
                File.WriteAllText(Browser, file);
            }))).ToArray();
    }

    /// <summary>Deletes the browser's folder and the numbers. false while it is open.</summary>
    internal bool SignOut()
    {
        if (IsOpen) return false;
        try
        {
            if (Directory.Exists(Profile)) Directory.Delete(Profile, true);
            File.Delete(Numbers);
            File.Delete(Browser);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---------- the page's text ----------

    private static readonly Regex Time = new(@"(?:(\d{1,2})월 (\d{1,2})일 )?(오전|오후) (\d{1,2}):(\d{2})에 초기화", RegexOptions.CultureInvariant);

    /// <summary>"오후 8:19에 초기화": the next such time; with a day: the nearest year. PC time zone, as the page shows it.</summary>
    internal static DateTimeOffset? ResetTime(string text, DateTimeOffset now)
    {
        var match = Time.Match(text);
        if (!match.Success) return null;
        int Number(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        var time = new TimeSpan(Number(4) % 12 + (match.Groups[3].Value == "오후" ? 12 : 0), Number(5), 0);
        DateTime today = now.LocalDateTime;
        if (!match.Groups[1].Success)
        {
            var first = new DateTimeOffset(today.Date + time);
            return first > now.AddMinutes(-1) ? first : new DateTimeOffset(today.Date.AddDays(1) + time);
        }
        return new[] { -1, 0, 1 }.Select(offset => today.Year + offset)
            .Where(year => Number(1) is >= 1 and <= 12 && Number(2) >= 1 && Number(2) <= DateTime.DaysInMonth(year, Number(1)))
            .Select(year => (DateTimeOffset?)new DateTimeOffset(new DateTime(year, Number(1), Number(2)) + time))
            .OrderBy(date => (date!.Value - now).Duration()).FirstOrDefault();
    }

    /// <summary>Each part by itself (the percentage stands before the time in one, after it in the other). Two different percentages in a part: not guessed.</summary>
    internal static Snapshot? Parse(string text, DateTimeOffset now)
    {
        var start = Regex.Match(text, @"^\s*현재 사용량\s*$", RegexOptions.Multiline);
        var week = Regex.Match(text, @"^\s*주간 한도\s*$", RegexOptions.Multiline);
        Quota? Part(Match from, Match to)
        {
            if (!from.Success) return null;
            int end = Math.Min(text.Length, to.Success && to.Index > from.Index ? Math.Min(to.Index, from.Index + 400) : from.Index + 200);
            string own = text[from.Index..end];
            var used = Regex.Matches(own, @"(\d+(?:\.\d+)?)\s*% 사용됨").Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToArray();
            return used.Length == 1 && used[0] <= 100 ? new Quota(used[0], ResetTime(own, now)) : null;
        }
        Quota? current = Part(start, week), weekly = Part(week, start);
        return current is null && weekly is null ? null : new Snapshot(current, weekly, now, PlanLabel: Plan(text));
    }

    private static readonly string[] Plans = ["Free", "Plus", "Pro", "Ultra"];

    /// <summary>A paid account has its badge on the page (PRO, a line of its own; two different ones: not guessed). Without one, being offered AI Plus means no plan.</summary>
    internal static string? Plan(string text)
    {
        var badges = Regex.Matches(text, @"^[ \t]*(PRO|PLUS|ULTRA)[ \t\r]*$", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Distinct().ToArray();
        if (badges.Length > 0) return badges.Length == 1 ? badges[0][..1] + badges[0][1..].ToLowerInvariant() : null;
        return text.Contains("AI Plus(으)로", StringComparison.Ordinal) && Regex.IsMatch(text, @"^\s*업그레이드\s*$", RegexOptions.Multiline) ? "Free" : null;
    }

    /// <summary>The same hash as the Antigravity CLI's account (UsageCli), so the two can be compared; the address is not kept.</summary>
    internal static string? AccountHash(string? address) => address is not null && Regex.IsMatch(address, @"^[^\s<>()]+@[^\s<>()]+$")
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("agy:" + address.ToLowerInvariant()))).ToLowerInvariant() : null;

    /// <summary>The Google AI plan belongs to the account: what the Gemini page said for this same account within a week, else null.</summary>
    internal string? PlanOf(string account, DateTimeOffset now) =>
        Saved(now, TimeSpan.FromDays(7)) is { Account: { } saved } last && saved.Equals(account, StringComparison.OrdinalIgnoreCase) ? last.Data.PlanLabel : null;

    // ---------- the last numbers, shared with the 3D office ----------

    internal (Snapshot Data, DateTimeOffset Changed, string? Account)? Saved(DateTimeOffset now, TimeSpan fresh)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Numbers));
            if (!UsageParser.Property(json.RootElement, "at").TryGetInt64Safe(out long milliseconds)) return null;
            var at = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            if (at > now || now - at >= fresh || UsageParser.Property(json.RootElement, "windows") is not { ValueKind: JsonValueKind.Array } windows) return null;
            Quota? Read(string kind)
            {
                foreach (var window in windows.EnumerateArray())
                    if (UsageParser.Property(window, "kind") is { ValueKind: JsonValueKind.String } name && name.GetString() == kind &&
                        UsageParser.Property(window, "used") is { ValueKind: JsonValueKind.Number } used && used.GetDouble() is >= 0 and <= 100 and var value)
                        return new Quota(value, UsageParser.Property(window, "resetsAt").TryGetInt64Safe(out long reset) ? DateTimeOffset.FromUnixTimeMilliseconds(reset) : null);
                return null;
            }
            Quota? current = Read("5h"), weekly = Read("week");
            if (current is null && weekly is null) return null;
            var changed = UsageParser.Property(json.RootElement, "changed").TryGetInt64Safe(out long mark) && mark <= milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(mark) : at;
            string? Words(string name) => UsageParser.Property(json.RootElement, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
            return (new Snapshot(current, weekly, at, PlanLabel: Plans.FirstOrDefault(plan => plan == Words("plan"))), changed, Words("account"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentOutOfRangeException) { return null; }
    }

    private void Save(Snapshot data, DateTimeOffset changed, string? account)
    {
        var windows = new[] { ("5h", data.FiveHour), ("week", data.Weekly) }.Where(window => window.Item2 is not null)
            .Select(window => new { kind = window.Item1, used = window.Item2!.Used, resetsAt = window.Item2.Reset?.ToUnixTimeMilliseconds() });
        try { File.WriteAllText(Numbers, JsonSerializer.Serialize(new { at = data.Retrieved.ToUnixTimeMilliseconds(), changed = changed.ToUnixTimeMilliseconds(), plan = data.PlanLabel, account, windows })); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // ---------- the question ----------

    internal async Task<(Snapshot Data, DateTimeOffset Next)> ReadAsync(bool force, CancellationToken cancellation)
    {
        var now = DateTimeOffset.UtcNow;
        UsageCliException SignIn() => new("로그인 필요", login: true) { Retry = Later };
        if (!SignedInOnce || OwnBrowser() is not { } browser) throw SignIn();
        var before = Saved(now, TimeSpan.MaxValue);
        if (before is { } saved)
        {
            var every = Every(saved.Data.Retrieved - saved.Changed, UserIdle.Gone);
            if (now - saved.Data.Retrieved < (force ? TimeSpan.FromSeconds(20) : every - TimeSpan.FromSeconds(5))) return (saved.Data, saved.Data.Retrieved + every);
        }
        // The sign-in window may just be closing; else the 3D office asks right now: its numbers come in a moment.
        for (int i = 0; force && i < 12 && IsOpen; i++) await Task.Delay(250, cancellation);
        using var turn = IsOpen ? null : TakeTurn();
        if (turn is null)
        {
            var soon = TimeSpan.FromSeconds(15);
            return Saved(now, TimeSpan.FromMinutes(30)) is { } last ? (last.Data, now + soon) : throw new UsageCliException("확인 중") { Retry = soon };
        }
        var (text, signedOut, account) = await (Page ?? ReadPageAsync)(browser, cancellation);
        cancellation.ThrowIfCancellationRequested();
        now = DateTimeOffset.UtcNow;
        if (Parse(text, now) is not { } data)
        {
            if (!signedOut) throw new UsageCliException("화면을 읽지 못함") { Retry = Later };
            try { File.Delete(Numbers); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw SignIn();
        }
        var changed = before is { } old && old.Data.FiveHour?.Used == data.FiveHour?.Used && old.Data.Weekly?.Used == data.Weekly?.Used ? old.Changed : now;
        // The badge can come later than the numbers: the same account keeps its plan.
        if (data.PlanLabel is null && account is not null && before?.Account == account) data = data with { PlanLabel = before?.Data.PlanLabel };
        Save(data, changed, account);
        return (data, now + Every(now - changed, UserIdle.Gone));
    }

    private FileStream? TakeTurn()
    {
        try
        {
            if (File.Exists(Turn) && DateTime.UtcNow - File.GetLastWriteTimeUtc(Turn) > TimeSpan.FromSeconds(90)) File.Delete(Turn);
            return new FileStream(Turn, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // The page's visible text and the address on the account button (hashed at once), "" unless there is one.
    private const string PageQuestion = """
        [location.host, document.body?.innerText ?? "", [...new Set([...document.querySelectorAll('a[href*="accounts.google.com"][aria-label*="@"]')].map((e) => (e.getAttribute("aria-label").match(/[^\s()<>:,]+@[^\s()<>:,]+/) ?? [""])[0]))].join(" ")]
        """;

    private async Task<(string Text, bool SignedOut, string? Account)> ReadPageAsync(string browser, CancellationToken cancellation)
    {
        string portFile = Path.Combine(Profile, "DevToolsActivePort");
        File.Delete(portFile);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Load);
        var info = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true };
        // Started from Explorer or with Windows, this app carries this mark; Edge then starts itself again and the one started here ends at once.
        info.Environment.Remove("__COMPAT_LAYER");
        foreach (string argument in (string[])[.. Hidden, "--user-data-dir=" + Profile, .. Base, UsageUrl]) info.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Win32Exception) { throw new UsageCliException("브라우저를 열지 못함") { Retry = Later }; }
        using var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        try
        {
            async Task<T> Until<T>(Func<Task<T?>> ask) where T : class
            {
                while (true)
                {
                    limit.Token.ThrowIfCancellationRequested();
                    if (process.HasExited) throw new UsageCliException("브라우저를 열지 못함") { Retry = Later };
                    try { if (await ask() is { } found) return found; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException) { }
                    await Task.Delay(150, limit.Token);
                }
            }
            string port = await Until(async () => int.TryParse((await File.ReadAllLinesAsync(portFile, limit.Token)).FirstOrDefault(), out int number) ? number.ToString(CultureInfo.InvariantCulture) : null);
            string address = await Until(async () =>
            {
                using var list = JsonDocument.Parse(await Local.GetStringAsync("http://127.0.0.1:" + port + "/json", limit.Token));
                foreach (var target in list.RootElement.EnumerateArray())
                    if (UsageParser.Property(target, "type").GetString() == "page") return UsageParser.Property(target, "webSocketDebuggerUrl").GetString();
                return null;
            });
            await socket.ConnectAsync(new Uri(address), limit.Token);
            string host = "", text = "";
            string? account = null;
            try
            {
                for (int id = 1; ; id++)
                {
                    using var answer = await SendAsync(socket, id, "Runtime.evaluate", new { expression = PageQuestion, returnByValue = true }, limit.Token);
                    var value = UsageParser.Property(UsageParser.Property(UsageParser.Property(answer.RootElement, "result"), "result"), "value");
                    if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 3) { host = value[0].GetString() ?? ""; text = value[1].GetString() ?? ""; account = AccountHash(value[2].GetString()); }
                    if (host == "accounts.google.com") return (text, true, null);
                    if (Parse(text, DateTimeOffset.UtcNow) is { FiveHour: not null, Weekly: not null }) return (text, false, account);
                    await Task.Delay(400, limit.Token);
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && text.Length > 0)
            { return (text, Regex.IsMatch(text, @"^\s*로그인\s*$", RegexOptions.Multiline), account); }
        }
        catch (Exception error) when (error is WebSocketException || error is OperationCanceledException && !cancellation.IsCancellationRequested)
        { throw new UsageCliException("화면을 읽지 못함") { Retry = Later }; }
        finally { await CloseAsync(process, socket); }
    }

    private static async Task<JsonDocument> SendAsync(ClientWebSocket socket, int id, string method, object parameters, CancellationToken cancellation)
    {
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["id"] = id, ["method"] = method, ["params"] = parameters }), WebSocketMessageType.Text, true, cancellation);
        var buffer = new byte[16 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer, cancellation);
                if (part.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
                message.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            var json = JsonDocument.Parse(message.ToArray());
            if (UsageParser.Property(json.RootElement, "id").TryGetInt64Safe(out long own) && own == id) return json;
            json.Dispose();
        }
    }

    /// <summary>Asked to close, so the folder stays whole; after 6 seconds this process tree is ended.</summary>
    private static async Task CloseAsync(Process process, ClientWebSocket socket)
    {
        try
        {
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            if (socket.State == WebSocketState.Open) (await SendAsync(socket, 1_000_000, "Browser.close", new { }, soon.Token)).Dispose();
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or JsonException) { }
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await process.WaitForExitAsync(wait.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        }
    }
}
