using System.Globalization;
using System.Text.Json;

namespace UsageMonitor;

internal sealed record Quota(double Used, DateTimeOffset? Reset)
{
    public double Remaining => 100 - Used;
    public bool Expired => Reset is { } date && date <= DateTimeOffset.UtcNow;
}

/// <summary>Model-scoped weekly limit (e.g. Fable) from the Claude usage response's <c>limits</c> array.</summary>
internal sealed record ScopedQuota(string Label, Quota Quota);

/// <summary>One of Antigravity's limits: a model group (Gemini, or Claude and GPT) over five hours or a week.</summary>
internal sealed record ModelQuota(bool Gemini, bool Weekly, Quota Quota)
{
    /// <summary>The stored Korean name, as every limit label.</summary>
    public string Title => (Gemini ? "Gemini " : "Claude·GPT ") + (Weekly ? "주간" : "5시간");
}

internal enum ServiceKind { Codex, Claude, Antigravity, Gemini }

internal sealed record Snapshot(Quota? FiveHour, Quota? Weekly, DateTimeOffset Retrieved,
    string? PrimaryLabel = null, string? SecondaryLabel = null, bool CodexPro = false, string? PlanLabel = null,
    IReadOnlyList<ScopedQuota>? Scoped = null, IReadOnlyList<ModelQuota>? Models = null)
{
    /// <summary>Antigravity only, in the order shown: Gemini 5 hours, weekly, then Claude·GPT.</summary>
    public IReadOnlyList<ModelQuota> ModelLimits => Models ?? [];
    public IReadOnlyList<ScopedQuota> ScopedWeekly => Scoped ?? [];
}

internal static class UsageParser
{
    /// <summary>Plan of <c>claude auth status</c>: subscriptionType and planTier ("max_5x").</summary>
    internal static string? ClaudePlan(JsonElement status)
    {
        var subscription = Property(status, "subscriptionType");
        if (subscription.ValueKind != JsonValueKind.String) return null;
        var tier = Property(status, "planTier");
        return subscription.GetString()?.ToLowerInvariant() switch
        {
            "free" => "Free",
            "pro" => "Pro",
            "max" => (tier.ValueKind == JsonValueKind.String ? tier.GetString() : null) switch
            {
                "max_5x" => "Max 5x",
                "max_20x" => "Max 20x",
                _ => "Max"
            },
            "ultra" => "Ultra",
            "team" => "Team",
            "enterprise" => "Enterprise",
            _ => null
        };
    }

    public static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    public static Quota? ParseWindow(JsonElement window, string usedKey, string resetKey, bool unix)
    {
        var used = Property(window, usedKey);
        if (used.ValueKind != JsonValueKind.Number || !used.TryGetDouble(out var percent) ||
            !double.IsFinite(percent) || percent < 0 || percent > 100) return null;
        DateTimeOffset? reset = null;
        var value = Property(window, resetKey);
        if (unix && value.TryGetInt64Safe(out var seconds))
        {
            try { reset = DateTimeOffset.FromUnixTimeSeconds(seconds); } catch (ArgumentOutOfRangeException) { }
        }
        else if (!unix && value.ValueKind == JsonValueKind.String &&
                 DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            reset = date;
        return new Quota(percent, reset);
    }

    internal static bool TryGetInt64Safe(this JsonElement element, out long value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value);
    }

    /// <summary>The <c>account/rateLimits/read</c> result of the Codex CLI; windows are told apart by their length.</summary>
    internal static Snapshot Codex(JsonElement root, DateTimeOffset timestamp)
    {
        var limits = Property(root, "rateLimits");
        Quota? five = null, week = null, month = null;
        foreach (var key in new[] { "primary", "secondary" })
        {
            var window = Property(limits, key);
            if (!Property(window, "windowDurationMins").TryGetInt64Safe(out var minutes)) continue;
            var quota = ParseWindow(window, "usedPercent", "resetsAt", true);
            if (minutes == 300) five = quota;
            if (minutes == 10080) week = quota;
            // The Free plan reports a single 30-day window instead of 5-hour and weekly ones.
            if (minutes == 43200) month = quota;
        }
        string? secondaryLabel = null;
        if (week is null && month is not null)
        {
            week = month;
            secondaryLabel = "월간";
        }
        var plan = Property(limits, "planType");
        string? planType = plan.ValueKind == JsonValueKind.String ? plan.GetString()?.ToLowerInvariant() : null;
        string? planLabel = planType switch
        {
            "free" => "Free",
            "go" => "Go",
            "plus" => "Plus",
            "pro" => "Pro",
            "prolite" => "Pro Lite",
            "promax" => "Pro Max",
            "team" => "Team",
            "business" => "Business",
            "enterprise" => "Enterprise",
            "edu" => "Edu",
            _ => null
        };
        return new Snapshot(five, week, timestamp, SecondaryLabel: secondaryLabel,
            CodexPro: planType is "pro" or "prolite" or "promax", PlanLabel: planLabel);
    }

    /// <summary>
    /// The newest limits in the end of a Codex session file: it tells them after every answer, so the CLI need not be started.
    /// Null: none there, or those of another limit than the account's own.
    /// </summary>
    internal static Snapshot? CodexLog(string text)
    {
        foreach (var line in text.Split('\n').Reverse())
        {
            if (!line.Contains("\"rate_limits\"")) continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                var payload = Property(json.RootElement, "payload");
                var limits = Property(payload, "rate_limits");
                var id = Property(limits, "limit_id");
                if (limits.ValueKind != JsonValueKind.Object || id.ValueKind == JsonValueKind.String && id.GetString() != "codex" ||
                    !DateTimeOffset.TryParse(Property(json.RootElement, "timestamp").GetString(), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) continue;
                object? Window(string name) => Property(limits, name) is { ValueKind: JsonValueKind.Object } window
                    ? new { usedPercent = Property(window, "used_percent"), windowDurationMins = Property(window, "window_minutes"), resetsAt = Property(window, "resets_at") } : null;
                var plan = Property(limits, "plan_type");
                using var same = JsonDocument.Parse(JsonSerializer.Serialize(new { rateLimits = new { primary = Window("primary"), secondary = Window("secondary"),
                    planType = plan.ValueKind == JsonValueKind.String ? plan.GetString() : null } }));
                var snapshot = Codex(same.RootElement, at);
                if (snapshot.FiveHour is not null || snapshot.Weekly is not null) return snapshot;
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { } // half a line, or another shape
        }
        return null;
    }

    /// <summary>
    /// The answer of <c>agy usage --json</c>: two groups of models, each with a five-hour and a weekly limit. Every limit it tells is
    /// kept apart; one that is missing, disabled or of another length is left out.
    /// </summary>
    internal static Snapshot Antigravity(JsonElement root, DateTimeOffset timestamp)
    {
        var groups = Property(Property(Property(root, "command"), "data"), "groups");
        if (groups.ValueKind != JsonValueKind.Array) groups = Property(root, "groups");
        var found = new List<ModelQuota>();
        foreach (var group in groups.ValueKind == JsonValueKind.Array ? groups.EnumerateArray().ToArray() : [])
        {
            var limits = Property(group, "buckets");
            if (limits.ValueKind != JsonValueKind.Array) continue;
            string name = (Text(group, "name") + " " + Text(limits.EnumerateArray().FirstOrDefault(), "id")).ToLowerInvariant();
            bool isGemini = name.Contains("gemini");
            if (!isGemini && !new[] { "claude", "gpt", "3p", "third" }.Any(name.Contains)) continue;
            foreach (var limit in limits.EnumerateArray())
            {
                var left = Property(limit, "remaining_fraction");
                if (Property(limit, "disabled").ValueKind == JsonValueKind.True || left.ValueKind != JsonValueKind.Number ||
                    !left.TryGetDouble(out double share) || !(share >= 0 && share <= 1)) continue;
                string window = (Text(limit, "window") ?? Text(limit, "id") ?? "").ToLowerInvariant();
                bool weekly = window.EndsWith("weekly");
                if (!weekly && !window.EndsWith("5h")) continue;
                // "0001-01-01" stands for no reset time.
                DateTimeOffset? reset = DateTimeOffset.TryParse(Text(limit, "reset_time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) &&
                    date.Year > 1970 ? date : null;
                var quota = new Quota(Math.Round((1 - share) * 100, 2), reset);
                // The same limit twice: the lower share left counts.
                int same = found.FindIndex(item => item.Gemini == isGemini && item.Weekly == weekly);
                if (same < 0) found.Add(new ModelQuota(isGemini, weekly, quota));
                else if (quota.Used > found[same].Quota.Used) found[same] = found[same] with { Quota = quota };
            }
        }
        return new Snapshot(null, null, timestamp, Models: found.OrderBy(item => !item.Gemini).ThenBy(item => item.Weekly).ToArray());
    }

    private static string? Text(JsonElement item, string name)
    {
        var value = Property(item, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}

internal sealed class UsageSource : IDisposable
{
    private readonly IUsageCli cli;
    private readonly List<FileSystemWatcher> watchers = new();
    private readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly string codexHome;
    private readonly string claudeHome;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationToken cancellation;
    private CancellationTokenSource? currentRequest;
    private int activity;
    private int signedIn;
    private long lastActivity;
    private string? changedFile;
    private long fileReadAt, toldAt = long.MinValue / 2;
    private bool look;
    private int failures;
    private bool healthy;
    private bool fetching;
    private TaskCompletionSource? fetchFinished;
    private Task? refreshTask;
    public bool Refreshing { get; private set; }
    private DateTimeOffset nextRequest;
    private DateTimeOffset lastRequest;
    private string? identity;
    private string? claudePlan;
    private string? claudePlanFor;
    private DateTimeOffset claudePlanAt;
    public ServiceKind Kind { get; }
    public bool Claude => Kind == ServiceKind.Claude;
    public bool Antigravity => Kind == ServiceKind.Antigravity;
    public bool Gemini => Kind == ServiceKind.Gemini;
    /// <summary>The Google AI plan of an Antigravity account, as the Gemini page last said.</summary>
    internal Func<string, string?> AccountPlan { get; init; } = account => GeminiWeb.Shared.PlanOf(account, DateTimeOffset.UtcNow);
    internal Func<bool, CancellationToken, Task<(Snapshot Data, DateTimeOffset Next)>> GeminiUsage { get; init; } = GeminiWeb.Shared.ReadAsync;
    public string Name => Kind.ToString();
    /// <summary>Set only when several Claude accounts are shown; null keeps the single-account look.</summary>
    public string? AccountLabel { get; private set; }
    /// <summary>Folder-based settings key of a Claude account in multi-account mode.</summary>
    public string? AccountKey { get; init; }
    public string DisplayName => AccountLabel is null ? Name : Name + " · " + AccountLabel;
    internal Func<Task>? AccountRefresh { get; set; }
    internal void SetAccountLabel(string? label)
    {
        if (AccountLabel == label) return;
        AccountLabel = label;
        if (!lifetime.IsCancellationRequested) Changed?.Invoke();
    }
    public string? Detail { get; private set; }
    public bool Enabled { get; private set; } = true;
    public bool Connecting { get; private set; }
    public Snapshot? Data { get; private set; }
    public string Status { get; private set; } = "연결 중";
    public bool Failed { get; private set; }
    /// <summary>The official CLI is missing or too old: the panel and the information window say so.</summary>
    public bool NeedsCli { get; private set; }
    public bool CliOutdated { get; private set; }
    /// <summary>Nobody can see the numbers (screen locked): nothing is asked until that ends.</summary>
    internal bool Away { get; private set; }
    internal void SetAway(bool away)
    {
        if (Away == away) return;
        Away = away;
        if (!away) Look();
    }

    /// <summary>Someone looks at the window: numbers older than a minute are asked now. Waits after errors stay.</summary>
    internal void Look()
    {
        if (!Enabled || Away || !healthy || Data is null || DateTimeOffset.UtcNow - Data.Retrieved < TimeSpan.FromMinutes(1)) return;
        look = true;
        if (nextRequest > DateTimeOffset.UtcNow) nextRequest = DateTimeOffset.UtcNow;
    }

    /// <summary>At rest: every 2 minutes, with nobody at the computer every 5. New work is noticed at once.</summary>
    internal static TimeSpan Rest(bool gone) => TimeSpan.FromMinutes(gone ? 5 : 2);

    internal bool HasActivity => Volatile.Read(ref activity) != 0;
    public event Action? Changed;

    internal void SetEnabled(bool enabled)
    {
        if (Enabled == enabled) return;
        Enabled = enabled;
        ForgetAccount();
        Failed = false;
        Status = enabled ? "연결 중" : "비활성";
        Reconnect();
        Changed?.Invoke();
    }

    private void ForgetAccount()
    {
        Data = null;
        Detail = null;
        identity = claudePlan = claudePlanFor = null;
    }

    /// <summary>Someone else signed in to this folder: their numbers, asked at once.</summary>
    internal void AccountChanged()
    {
        if (!Enabled || Connecting || lifetime.IsCancellationRequested) return;
        ForgetAccount();
        Failed = false;
        Status = "연결 중";
        Reconnect();
        Changed?.Invoke();
    }

    internal void Reconnect()
    {
        currentRequest?.Cancel();
        nextRequest = default;
        lastRequest = default;
        healthy = NeedsCli = CliOutdated = false;
        failures = 0;
        Interlocked.Exchange(ref activity, 1);
    }

    internal Task RefreshAsync()
    {
        if (Refreshing) return refreshTask ?? Task.CompletedTask;
        if (!Enabled || Connecting || lifetime.IsCancellationRequested) return Task.CompletedTask;
        Refreshing = true;
        refreshTask = RefreshCoreAsync();
        return refreshTask;
    }

    private async Task RefreshCoreAsync()
    {
        // Yield before notifying controls so all callers share the same in-flight task.
        await Task.Yield();
        try
        {
            if (!lifetime.IsCancellationRequested) Changed?.Invoke();
            if (fetchFinished is { } pending) await pending.Task;
            if (!Enabled || Connecting || lifetime.IsCancellationRequested) return;
            Status = "로그인·사용량 확인 중";
            Changed?.Invoke();
            claudePlanFor = null; // a manual refresh also asks for the plan again
            await TickAsync(true);
            if (!Failed && Data is not null) Status = "연결 확인됨 · 방금 갱신";
        }
        finally
        {
            Refreshing = false;
            if (!lifetime.IsCancellationRequested) Changed?.Invoke();
        }
    }

    internal void SetConnecting(bool connecting)
    {
        if (Connecting == connecting) return;
        Connecting = connecting;
        Reconnect();
        if (connecting) ForgetAccount();
        Failed = false;
        Status = !Enabled ? "비활성" : connecting ? "브라우저 로그인 대기 중" : "연결 중";
        Changed?.Invoke();
    }

    public UsageSource(bool claude, IUsageCli? cli = null, string? claudeDirectory = null)
        : this(claude ? ServiceKind.Claude : ServiceKind.Codex, cli, claudeDirectory) { }

    public UsageSource(ServiceKind kind, IUsageCli? cli = null, string? claudeDirectory = null)
    {
        Kind = kind;
        this.cli = cli ?? UsageCli.Shared;
        cancellation = lifetime.Token;
        codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(home, ".codex");
        claudeHome = claudeDirectory ?? Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(home, ".claude");
        if (Gemini) return; // a web page: no folder tells that it is used
        // Its conversations; asking for the usage does not write there.
        if (Antigravity) { Watch(Path.Combine(home, ".gemini", "antigravity-cli", "brain"), "*.jsonl", true); return; }
        Watch(Path.Combine(Claude ? claudeHome : codexHome, Claude ? "projects" : "sessions"), "*.jsonl", true);
        Watch(Claude ? claudeHome : codexHome, Claude ? ".credentials.json" : "auth.json", false, signIn: true);
    }

    /// <summary>
    /// One question starts a program (about 3 s of processor time). Files changed and quiet for 5 s = an answer ended or paused:
    /// 30 s after the last question; still working: 60 s; at rest: <paramref name="next"/> (Rest). Errors keep their own wait.
    /// </summary>
    internal static bool RequestDue(bool healthy, bool active, TimeSpan quiet, DateTimeOffset now, DateTimeOffset next, DateTimeOffset last)
    {
        if (now >= next) return true;
        return healthy && active && now - last >= TimeSpan.FromSeconds(quiet >= TimeSpan.FromSeconds(5) ? 30 : 60);
    }

    /// <summary>The numbers Codex wrote with its last answer, when they are newer and of the same plan and limits.</summary>
    private async Task ReadCodexLogAsync()
    {
        if (!healthy || Data is null || Environment.TickCount64 - fileReadAt < 2000 || Interlocked.Exchange(ref changedFile, null) is not { } file) return;
        fileReadAt = Environment.TickCount64;
        var told = await Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(-Math.Min(stream.Length, 128 * 1024), SeekOrigin.End);
                using var reader = new StreamReader(stream);
                return UsageParser.CodexLog(reader.ReadToEnd());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        });
        if (told is null || fetching || !healthy || Data is not { } shown || lifetime.IsCancellationRequested || told.Retrieved <= shown.Retrieved || told.Retrieved > DateTimeOffset.UtcNow.AddMinutes(1) ||
            told.PlanLabel != shown.PlanLabel || told.SecondaryLabel != shown.SecondaryLabel || shown.FiveHour is not null && told.FiveHour is null || shown.Weekly is not null && told.Weekly is null) return;
        Data = told;
        toldAt = Environment.TickCount64;
        lastRequest = DateTimeOffset.UtcNow;
        nextRequest = lastRequest + Rest(UserIdle.Gone);
        Changed?.Invoke();
    }

    private async Task ReadClaudeAsync()
    {
        // Whose numbers these are: the account named in .claude.json (no login data), else the folder.
        var info = await Task.Run(() => ClaudeAccounts.ReadInfo(ClaudeAccounts.ConfigFileFor(home, claudeHome)), cancellation);
        string current = info is null ? identity ?? "folder" : info.AccountUuid is null ? "folder" : info.AccountUuid + ":" + info.OrganizationUuid;
        if (identity is not null && identity != current) { Data = null; claudePlan = null; claudePlanFor = null; }
        identity = current;
        string text = await cli.ClaudeUsageAsync(claudeHome, cancellation);
        cancellation.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var snapshot = UsageText.Claude(text, now, claudePlan);
        bool numbers = snapshot.FiveHour is not null || snapshot.Weekly is not null;
        if (numbers) Data = snapshot;
        // The plan once per account, then every 6 hours. Without numbers the same answer tells a missing login from an unknown text.
        if (!numbers || claudePlanFor != current || now - claudePlanAt > TimeSpan.FromHours(6))
        {
            bool signedIn = false;
            try
            {
                using var status = JsonDocument.Parse(await cli.ClaudeStatusAsync(claudeHome, cancellation));
                cancellation.ThrowIfCancellationRequested();
                signedIn = UsageParser.Property(status.RootElement, "loggedIn").ValueKind == JsonValueKind.True;
                claudePlan = UsageParser.ClaudePlan(status.RootElement);
                claudePlanFor = current;
                claudePlanAt = now;
                if (numbers) Data = snapshot with { PlanLabel = claudePlan };
            }
            catch (Exception error) when (numbers && error is (JsonException or UsageCliException)) { } // the numbers count more than the plan
            if (!numbers) throw signedIn ? new UsageCliException("한도 정보 없음") : new UsageCliException("로그인 필요", login: true);
        }
        Detail = claudePlan is null ? "요금제 정보 없음" : null;
    }

    private async Task ReadCodexAsync()
    {
        using var json = JsonDocument.Parse(await cli.CodexLimitsAsync(codexHome, cancellation));
        cancellation.ThrowIfCancellationRequested();
        var account = UsageParser.Property(json.RootElement, "accountId");
        string current = account.ValueKind == JsonValueKind.String ? account.GetString()! : "";
        if (identity is not null && identity != current) Data = null;
        identity = current;
        var snapshot = UsageParser.Codex(json.RootElement, DateTimeOffset.UtcNow);
        if (snapshot.FiveHour is null && snapshot.Weekly is null)
        {
            // A successful answer without known windows means the earlier plan and quota are no longer current.
            Data = null;
            throw new UsageCliException("한도 정보 없음");
        }
        Data = snapshot;
    }

    private async Task ReadAntigravityAsync()
    {
        var (account, usage) = await cli.AntigravityUsageAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (identity is not null && identity != account) Data = null;
        identity = account;
        using var json = JsonDocument.Parse(usage);
        var snapshot = UsageParser.Antigravity(json.RootElement, DateTimeOffset.UtcNow);
        if (snapshot.ModelLimits.Count == 0) throw new UsageCliException("한도 정보 없음");
        Data = snapshot with { PlanLabel = AccountPlan(account) }; // the CLI names no plan
    }

    // Folders a new installation has not made yet: tried again before each question.
    private readonly List<(string Directory, string Filter, bool Recursive, bool SignIn)> missing = new();

    private void WatchMissing()
    {
        var again = missing.ToArray();
        missing.Clear();
        foreach (var (directory, filter, recursive, signIn) in again) Watch(directory, filter, recursive, signIn);
    }

    /// <param name="signIn">A login file: only that it changed, never its content. A new login is asked about even after failures.</param>
    private void Watch(string directory, string filter, bool recursive, bool signIn = false)
    {
        if (!Directory.Exists(directory)) { missing.Add((directory, filter, recursive, signIn)); return; }
        void MarkActive(string? file = null)
        {
            if (!signIn && file is not null) Interlocked.Exchange(ref changedFile, file);
            Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
            Interlocked.Exchange(ref activity, 1);
            if (signIn) Interlocked.Exchange(ref signedIn, 1);
        }
        var watcher = new FileSystemWatcher(directory, filter)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
        };
        watcher.Changed += (_, e) => MarkActive(e.FullPath);
        watcher.Created += (_, e) => MarkActive(e.FullPath);
        watcher.Renamed += (_, _) => MarkActive();
        watcher.Error += (_, _) => MarkActive();
        watcher.EnableRaisingEvents = true;
        watchers.Add(watcher);
    }

    public async Task TickAsync(bool force = false)
    {
        if (Away && !force) return;
        if (AccountRefresh is { } refreshAccounts && !lifetime.IsCancellationRequested) await refreshAccounts();
        if (!Enabled || Connecting || fetching || lifetime.IsCancellationRequested) return;
        var now = DateTimeOffset.UtcNow;
        // Multiple transcript writes are combined; the CLI is never asked for every line.
        if (Kind == ServiceKind.Codex && !force)
        {
            await ReadCodexLogAsync();
            if (!Enabled || Connecting || fetching || lifetime.IsCancellationRequested) return;
        }
        bool active = HasActivity;
        if (active && Environment.TickCount64 - toldAt < 60_000) // that answer's numbers are here already
        {
            Interlocked.Exchange(ref activity, 0);
            active = false;
        }
        bool login = Volatile.Read(ref signedIn) != 0 && now - lastRequest >= TimeSpan.FromSeconds(15);
        if (!force && !login && !RequestDue(healthy, active, TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref lastActivity)), now, nextRequest, lastRequest)) return;
        Interlocked.Exchange(ref activity, 0);
        Interlocked.Exchange(ref signedIn, 0);
        if (missing.Count > 0) WatchMissing();
        fetching = true;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fetchFinished = finished;
        using var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        currentRequest = requestLifetime;
        cancellation = requestLifetime.Token;
        lastRequest = now;
        nextRequest = now.AddSeconds(15);
        bool looked = look;
        look = false;
        try
        {
            DateTimeOffset? next = null;
            if (Gemini)
            {
                var (data, then) = await GeminiUsage(force || looked, cancellation);
                cancellation.ThrowIfCancellationRequested();
                (Data, next) = (data, then);
            }
            else await (Claude ? ReadClaudeAsync() : Antigravity ? ReadAntigravityAsync() : ReadCodexAsync());
            Failed = NeedsCli = CliOutdated = false;
            Status = "자동 갱신";
            healthy = true;
            failures = 0;
            Interlocked.Exchange(ref signedIn, 0); // the CLI may have renewed its own login just now
            nextRequest = next ?? DateTimeOffset.UtcNow + Rest(UserIdle.Gone);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or OperationCanceledException)
        {
            if (cancellation.IsCancellationRequested) return;
            Failed = true;
            healthy = false;
            NeedsCli = error is UsageCliException { Setup: true };
            CliOutdated = error is UsageCliException { Old: true };
            bool needsLogin = error is UsageCliException { Login: true };
            if (needsLogin)
            {
                Data = null;
                Detail = null;
            }
            Status = error switch
            {
                InvalidOperationException => error.Message,
                JsonException => "데이터 확인 필요",
                _ => "연결 실패 · 자동 재시도"
            };
            // Counted from the end (a hung CLI took 30 s); again and again: up to 10 minutes apart.
            int wait = needsLogin ? 60 : Math.Min(600, 60 << Math.Min(failures++, 4));
            var retry = DateTimeOffset.UtcNow + ((error as UsageCliException)?.Retry ?? TimeSpan.FromSeconds(wait));
            if (nextRequest < retry) nextRequest = retry;
        }
        finally
        {
            fetching = false;
            currentRequest = null;
            fetchFinished = null;
            finished.TrySetResult();
            if (!lifetime.IsCancellationRequested) Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        foreach (var watcher in watchers) watcher.Dispose();
        lifetime.Dispose();
    }
}
