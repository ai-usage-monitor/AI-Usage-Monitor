using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UsageMonitor;

/// <summary>Problem to show as is. Login: the old numbers go away. Setup: the CLI itself is missing or too old.</summary>
internal sealed class UsageCliException(string message, bool login = false, bool setup = false, bool old = false) : InvalidOperationException(message)
{
    internal bool Login { get; } = login || setup || old;
    internal bool Setup { get; } = setup || old;
    internal bool Old { get; } = old;
    /// <summary>When to ask again, instead of the usual wait.</summary>
    internal TimeSpan? Retry { get; init; }
    internal static UsageCliException Missing() => new("CLI 설치 필요", setup: true);
    internal static UsageCliException Outdated() => new("CLI 업데이트 필요", old: true);
}

/// <summary>Usage questions to the official CLIs. The answers may hold account details: parse them, never show or log them.</summary>
internal interface IUsageCli
{
    /// <summary>The text of <c>/usage</c> for one Claude Code folder.</summary>
    Task<string> ClaudeUsageAsync(string directory, CancellationToken cancellation);
    /// <summary>The JSON of <c>claude auth status</c> for one Claude Code folder.</summary>
    Task<string> ClaudeStatusAsync(string directory, CancellationToken cancellation);
    /// <summary>The <c>account/rateLimits/read</c> result of <c>codex app-server</c>.</summary>
    Task<string> CodexLimitsAsync(string directory, CancellationToken cancellation);
    /// <summary>The JSON of <c>agy usage --json</c>, and a one-way mark of the signed-in account (never the address itself).</summary>
    Task<(string Account, string Usage)> AntigravityUsageAsync(CancellationToken cancellation);
}

/// <summary>
/// Asks the official CLIs, the same way as the 3D office (limits/cli.js there). This app opens no login file and
/// sees no token: the CLI signs in, renews and asks its own service. No model is called. One program at a time, hidden,
/// 30 seconds; on timeout or cancel only the started process tree ends.
/// </summary>
internal sealed class UsageCli : IUsageCli
{
    internal static readonly UsageCli Shared = new();
    internal static readonly Version MinimumClaude = new(2, 1, 317);
    internal static readonly Version MinimumAntigravity = new(1, 5, 22);
    /// <summary>One fixed id, so the CLI leaves no folder per question; the 3D office hides this session.</summary>
    internal const string UsageSession = "5f0c1d8e-3b52-4a55-9f0e-6d1b7c2a9e10";
    private const int MaxOutput = 256 * 1024;
    private static readonly string[] ClaudeUsageArguments =
    [
        "-p", "/usage", "--output-format", "json", "--no-session-persistence", "--session-id", UsageSession,
        "--setting-sources", "", "--strict-mcp-config", "--tools", "" // no hooks, plugins, MCP servers or tools
    ];
    // Another login than the folder's own must not answer, nor may the CLI think it runs inside another session.
    private static readonly Regex Foreign = new("^(CLAUDECODE$|CLAUDE_CODE_(?!GIT_BASH_PATH$)|ANTHROPIC_|OPENAI_API_KEY$|CODEX_API_KEY$|ELECTRON_RUN_AS_NODE$)", RegexOptions.IgnoreCase);

    private readonly Func<bool, OfficialLogin.LoginCommand?> find;
    private readonly Func<OfficialLogin.LoginCommand?> findAntigravity;
    private readonly TimeSpan timeout;
    private readonly string home;
    private readonly SemaphoreSlim turn = new(1, 1);
    private volatile Process? running;
    private volatile bool stopped;
    private readonly HashSet<string> current = new(StringComparer.OrdinalIgnoreCase); // CLI files whose version is fine

    internal UsageCli(Func<bool, OfficialLogin.LoginCommand?>? find = null, TimeSpan? timeout = null, string? home = null, Func<OfficialLogin.LoginCommand?>? findAntigravity = null)
    {
        this.find = find ?? OfficialLogin.FindCommand;
        this.findAntigravity = findAntigravity ?? OfficialLogin.FindAntigravityCommand;
        this.timeout = timeout ?? TimeSpan.FromSeconds(30);
        this.home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public Task<string> ClaudeUsageAsync(string directory, CancellationToken cancellation) => InTurn(async () =>
    {
        string output = await RunAsync(await ClaudeAsync(directory, cancellation), ClaudeUsageArguments, ClaudeFolder(directory), cancellation);
        try
        {
            using var json = JsonDocument.Parse(output);
            var result = UsageParser.Property(json.RootElement, "result");
            return result.ValueKind == JsonValueKind.String ? result.GetString()! : "";
        }
        catch (JsonException) { return ""; }
    }, cancellation);

    public Task<string> ClaudeStatusAsync(string directory, CancellationToken cancellation) => InTurn(async () =>
        await RunAsync(await ClaudeAsync(directory, cancellation), ["auth", "status"], ClaudeFolder(directory), cancellation), cancellation);

    public Task<string> CodexLimitsAsync(string directory, CancellationToken cancellation) => InTurn(() =>
    {
        var command = Program(false);
        // A made-up folder that does not exist would stop the CLI; without the variable it uses its own default.
        return RunAsync(command, ["app-server"], [("CODEX_HOME", Directory.Exists(directory) ? directory : null)], cancellation, CodexTalk);
    }, cancellation);

    // Its own Google sign-in only: with an API key there is no such answer.
    private static readonly (string, string?)[] AntigravityVariables =
        [("AGY_CLI_DISABLE_AUTO_UPDATE", "true"), ("AGY_ADC_AUTH", null), ("GEMINI_API_KEY", null), ("GOOGLE_API_KEY", null)];

    public Task<(string Account, string Usage)> AntigravityUsageAsync(CancellationToken cancellation) => InTurn(async () =>
    {
        var login = findAntigravity() ?? throw UsageCliException.Missing();
        var command = new OfficialLogin.LoginCommand(login.FileName, login.Arguments.SkipLast(1).ToArray());
        await CheckVersionAsync(command, MinimumAntigravity, AntigravityVariables, cancellation);
        // Signed out, the usage question could open a browser: it is asked only after the status says yes.
        string status = await RunAsync(command, ["login", "--status"], AntigravityVariables, cancellation, loginQuestion: true);
        string usage = await RunAsync(command, ["usage", "--json"], AntigravityVariables, cancellation);
        string who = Regex.Match(status, @"[^\s<>()]+@[^\s<>()]+").Value.ToLowerInvariant();
        return (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("agy:" + who))), usage);
    }, cancellation);

    /// <summary>The app ends: a question that still runs ends with it, and none starts after it.</summary>
    internal void Stop() { stopped = true; if (running is { } process) End(process); }

    private static void End(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException) { }
    }

    // Off the UI thread: looking for files and starting a program can be slow.
    private async Task<T> InTurn<T>(Func<Task<T>> ask, CancellationToken cancellation)
    {
        await turn.WaitAsync(cancellation);
        try { return await Task.Run(ask, cancellation); }
        finally { turn.Release(); }
    }

    /// <summary>File name and arguments in front of the subcommand (the script when node runs it).</summary>
    private OfficialLogin.LoginCommand Program(bool claude)
    {
        var login = find(claude) ?? throw UsageCliException.Missing();
        return new(login.FileName, login.Arguments.SkipLast(claude ? 2 : 1).ToArray());
    }

    private async Task<OfficialLogin.LoginCommand> ClaudeAsync(string directory, CancellationToken cancellation)
    {
        var command = Program(true);
        await CheckVersionAsync(command, MinimumClaude, ClaudeFolder(directory), cancellation);
        return command;
    }

    /// <summary>Once per file. An older CLI could lose a renewed login, so it is asked for nothing but its version.</summary>
    private async Task CheckVersionAsync(OfficialLogin.LoginCommand command, Version minimum, (string, string?)[] variables, CancellationToken cancellation)
    {
        string key = string.Join('|', command.Arguments.Prepend(command.FileName));
        if (current.Contains(key)) return;
        var match = Regex.Match(await RunAsync(command, ["--version"], variables, cancellation), @"^\s*(\d+\.\d+\.\d+)(\s|$)");
        if (!match.Success) return;
        if (Version.Parse(match.Groups[1].Value) < minimum) throw UsageCliException.Outdated();
        current.Add(key);
    }

    // ~/.claude without the variable, as plain `claude` runs: with it the CLI would look for another .claude.json.
    private (string, string?)[] ClaudeFolder(string directory) =>
        [("CLAUDE_CONFIG_DIR", ClaudeAccounts.SamePath(directory, Path.Combine(home, ".claude")) ? null : directory)];

    /// <summary>One line of the Codex app-server in, the next message out; a finished answer ends the talk.</summary>
    private static (string? Send, string? Answer) CodexTalk(string? line)
    {
        if (line is null)
            return ("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"ai-usage-monitor","title":"AI Usage Monitor","version":"1"}}}""", null);
        try
        {
            using var json = JsonDocument.Parse(line);
            var id = UsageParser.Property(json.RootElement, "id");
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int number)) return default;
            var error = UsageParser.Property(json.RootElement, "error");
            if (error.ValueKind == JsonValueKind.Object)
            {
                var message = UsageParser.Property(error, "message");
                string why = message.ValueKind == JsonValueKind.String ? message.GetString()! : "";
                // An older app-server lists the questions it knows, 'account/login/start' among them.
                if (Regex.IsMatch(why, "unknown variant|method not found", RegexOptions.IgnoreCase)) throw UsageCliException.Outdated();
                throw Regex.IsMatch(why, @"authentication required|\b401\b|unauthori[sz]ed", RegexOptions.IgnoreCase) ? new UsageCliException("로그인 필요", login: true) : new UsageCliException("조회 실패 · 자동 재시도");
            }
            if (number == 1) return ("{\"method\":\"initialized\"}\n{\"id\":2,\"method\":\"account/rateLimits/read\"}", null);
            return number == 2 ? (null, UsageParser.Property(json.RootElement, "result").GetRawText()) : default;
        }
        catch (JsonException) { return default; }
    }

    /// <param name="variables">Environment variables to set, or to take away (null).</param>
    /// <param name="loginQuestion">The CLI answers "signed out" with its exit code.</param>
    private async Task<string> RunAsync(OfficialLogin.LoginCommand command, IEnumerable<string> arguments, (string Name, string? Value)[] variables,
        CancellationToken cancellation, Func<string?, (string? Send, string? Answer)>? talk = null, bool loginQuestion = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);
        var start = OfficialLogin.CreateStartInfo(new(command.FileName, command.Arguments.Concat(arguments).ToArray()), home);
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (string name in start.Environment.Keys.Where(name => Foreign.IsMatch(name)).ToArray()) start.Environment.Remove(name);
        foreach (var (name, value) in variables)
            if (value is null) start.Environment.Remove(name); else start.Environment[name] = value;
        if (stopped) throw new OperationCanceledException();
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new UsageCliException("CLI 실행 실패 · 자동 재시도");
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        { throw new UsageCliException("CLI 실행 실패 · 자동 재시도"); }
        running = process;
        if (stopped) End(process); // it started while the app ended
        try
        {
            _ = DrainAsync(process.StandardError); // drained, never kept
            if (talk is null)
            {
                process.StandardInput.Close(); // an open one makes the CLI wait 3 s for text
                string output = await ReadAsync(process.StandardOutput, limit.Token);
                await process.WaitForExitAsync(limit.Token);
                if (loginQuestion && process.ExitCode != 0) throw new UsageCliException("로그인 필요", login: true);
                return output;
            }
            string? next = talk(null).Send;
            while (true)
            {
                if (next is not null)
                {
                    await process.StandardInput.WriteAsync((next + "\n").AsMemory(), limit.Token);
                    await process.StandardInput.FlushAsync(limit.Token);
                }
                string line = await process.StandardOutput.ReadLineAsync(limit.Token) ?? throw new UsageCliException("조회 실패 · 자동 재시도");
                (next, string? answer) = talk(line);
                if (answer is null) continue;
                // It ends by itself once its input closes, with the work it started; ended by us only when it does not.
                process.StandardInput.Close();
                using var leave = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                leave.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    _ = DrainAsync(process.StandardOutput);
                    await process.WaitForExitAsync(leave.Token);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
                return answer;
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new UsageCliException("CLI 응답 없음 · 자동 재시도"); }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        { throw new UsageCliException("조회 실패 · 자동 재시도"); }
        finally
        {
            End(process);
            running = null;
        }
    }

    private static async Task<string> ReadAsync(StreamReader reader, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellation)) > 0)
            if (text.Length + read <= MaxOutput) text.Append(buffer, 0, read);
        return text.ToString();
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        try { while (await reader.ReadAsync(buffer.AsMemory()) > 0) { } }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
    }
}

/// <summary>What the CLIs print, turned into a snapshot. Anything missing or out of range stays missing.</summary>
internal static class UsageText
{
    // Current session: 3% used · 19m of 5h · resets Dec 23, 3:30pm (Asia/Seoul)
    // Current week (all models): 23% used · ... / Current week (Fable): 9% used · ...
    private static readonly Regex Line = new(@"^\s*Current (?:(session)|week(?: \(([^)@]+)\))?):\s*(\d+(?:\.\d+)?)% used\b(.*)$", RegexOptions.IgnoreCase);
    private static readonly Regex Resets = new(@"\bresets (?:([a-z]{3})[a-z]* (\d{1,2})(?:, (\d{4}))?(?:,| at) )?(\d{1,2})(?::(\d{2}))? ?(am|pm) \(([^)]+)\)", RegexOptions.IgnoreCase);
    private const string Months = "janfebmaraprmayjunjulaugsepoctnovdec";

    internal static Snapshot Claude(string text, DateTimeOffset now, string? plan = null)
    {
        Quota? session = null, week = null;
        var models = new List<ScopedQuota>();
        foreach (string line in text.Split('\n'))
        {
            var match = Line.Match(line.TrimEnd('\r'));
            if (!match.Success || !double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double used) || used > 100) continue;
            var quota = new Quota(used, Reset(match.Groups[4].Value, now));
            string model = match.Groups[2].Value.Trim();
            if (match.Groups[1].Success) session ??= quota;
            else if (model.Length == 0 || model.Equals("all models", StringComparison.OrdinalIgnoreCase)) week ??= quota;
            else models.Add(new ScopedQuota(model.Length > 20 ? model[..20] : model, quota));
        }
        return new Snapshot(session, week, now, PlanLabel: plan, Scoped: models);
    }

    /// <summary>The named time in its zone. Without a year the nearest one, without a day the next one.</summary>
    internal static DateTimeOffset? Reset(string text, DateTimeOffset now)
    {
        var match = Resets.Match(text);
        if (!match.Success || !TimeZoneInfo.TryFindSystemTimeZoneById(match.Groups[7].Value, out var zone)) return null;
        int hour = int.Parse(match.Groups[4].Value) % 12 + (match.Groups[6].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        int minute = match.Groups[5].Success ? int.Parse(match.Groups[5].Value) : 0;
        if (minute > 59) return null;
        var today = TimeZoneInfo.ConvertTime(now, zone);
        DateTimeOffset At(DateTime day)
        {
            var wall = DateTime.SpecifyKind(day.Date.AddHours(hour).AddMinutes(minute), DateTimeKind.Unspecified);
            return new DateTimeOffset(wall, zone.GetUtcOffset(wall)).ToUniversalTime();
        }
        if (!match.Groups[1].Success)
            return new[] { 0, 1 }.Select(days => At(today.Date.AddDays(days))).First(at => at > now.AddMinutes(-1));
        int month = Months.IndexOf(match.Groups[1].Value.ToLowerInvariant(), StringComparison.Ordinal);
        if (month < 0 || month % 3 != 0) return null;
        month = month / 3 + 1;
        int date = int.Parse(match.Groups[2].Value);
        int[] years = match.Groups[3].Success ? [int.Parse(match.Groups[3].Value)] : [today.Year - 1, today.Year, today.Year + 1];
        return years.Where(year => year is > 1 and < 9999 && date >= 1 && date <= DateTime.DaysInMonth(year, month))
            .Select(year => (DateTimeOffset?)At(new DateTime(year, month, date))).OrderBy(at => (at!.Value - now).Duration()).FirstOrDefault();
    }
}
