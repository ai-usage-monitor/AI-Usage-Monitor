using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace UsageMonitor;

internal sealed class OfficialLogin : IDisposable
{
    /// <param name="window">The sign-in may ask for a code, so it gets a console window of its own.</param>
    internal sealed class LoginCommand(string fileName, IReadOnlyList<string> arguments, bool window = false)
    {
        public string FileName { get; } = fileName;
        public IReadOnlyList<string> Arguments { get; } = arguments;
        public bool Window { get; } = window;
    }

    private readonly object gate = new();
    private Process? running;
    private CancellationTokenSource? runningCancellation;
    private bool disposed;

    public static bool IsAvailable(bool claude) => FindCommand(claude) is not null;
    public static bool IsAvailable(ServiceKind kind) => kind == ServiceKind.Gemini ? GeminiWeb.Shared.LoginCommands().Count > 0 : kind == ServiceKind.Antigravity ? FindAntigravityCommand() is not null : IsAvailable(kind == ServiceKind.Claude);

    public static Uri InstallationUrl(ServiceKind kind) => kind == ServiceKind.Antigravity
        ? new Uri("https://antigravity.google/docs/cli/getting-started") : InstallationUrl(kind == ServiceKind.Claude);

    public static Uri InstallationUrl(bool claude) => new(claude
        ? "https://code.claude.com/docs/en/setup"
        : "https://developers.openai.com/codex/cli/");

    internal static LoginCommand? FindCommand(bool claude)
    {
        // Desktop ships its own Code binary; a separate npm installation may be older.
        if (claude && FindDesktopClaudeCommand(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) is { } desktop)
            return desktop;
        return FindCommand(claude, (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    internal static LoginCommand? FindDesktopClaudeCommand(string local)
    {
        try
        {
            string root = Path.Combine(local, "Claude-Data");
            if (!Directory.Exists(root)) return null;
            var profiles = Directory.EnumerateDirectories(root, "claude_*").Append(root);
            var candidates = new List<(Version Version, string Path)>();
            foreach (string profile in profiles)
            {
                string code = Path.Combine(profile, "claude-code");
                if (!Directory.Exists(code)) continue;
                foreach (string directory in Directory.EnumerateDirectories(code))
                {
                    if (!Version.TryParse(Path.GetFileName(directory), out var version) || version < new Version(2, 1, 317)) continue;
                    foreach (string build in Directory.EnumerateDirectories(directory))
                    {
                        string executable = Path.Combine(build, "claude.exe");
                        if (File.Exists(executable)) candidates.Add((version, executable));
                    }
                }
            }
            string? selected = candidates.OrderByDescending(candidate => candidate.Version).Select(candidate => candidate.Path).FirstOrDefault();
            return selected is null ? null : new(selected, new[] { "auth", "login" });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    internal static LoginCommand? FindAntigravityCommand() => FindAntigravityCommand(
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Google's own Windows installer puts it in <c>%LOCALAPPDATA%\agy\bin</c>, not always on the path.</summary>
    internal static LoginCommand? FindAntigravityCommand(IEnumerable<string> pathDirectories, string local)
    {
        string? file = pathDirectories.Select(CanonicalDirectory).OfType<string>().Append(Path.Combine(local, "agy", "bin"))
            .Select(directory => Path.Combine(directory, "agy.exe")).FirstOrDefault(File.Exists);
        return file is null ? null : new(file, ["login"], window: true);
    }

    // Uses only known native/script entry points; never executes a .cmd/.ps1 shim.
    internal static LoginCommand? FindCommand(bool claude, IEnumerable<string> pathDirectories, string home, string roaming, string? local = null)
    {
        string[] paths = pathDirectories.Select(CanonicalDirectory).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string name = claude ? "claude" : "codex";
        string[] login = claude ? ["auth", "login"] : ["login"];
        foreach (string directory in paths)
        {
            string candidate = Path.Combine(directory, name + ".exe");
            if (File.Exists(candidate)) return new(candidate, login);
        }
        if (claude)
        {
            string candidate = Path.Combine(home, ".local", "bin", "claude.exe");
            if (File.Exists(candidate)) return new(candidate, login);
        }
        else if (local is not null)
        {
            // OpenAI's own Windows installer.
            string candidate = Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            if (File.Exists(candidate)) return new(candidate, login);
        }
        string[] npmDirectories = paths.Append(Path.Combine(roaming, "npm"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] architectures = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? ["arm64", "x64"] : ["x64", "arm64"];
        foreach (string npm in npmDirectories)
        {
            string root = Path.Combine(npm, "node_modules", claude ? "@anthropic-ai" : "@openai", claude ? "claude-code" : "codex");
            if (claude)
            {
                string native = Path.Combine(root, "bin", "claude.exe");
                if (File.Exists(native)) return new(native, login);
            }
            foreach (string architecture in architectures)
            {
                string package = (claude ? "claude-code-win32-" : "codex-win32-") + architecture;
                string target = architecture == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
                string[] candidates = claude
                    ? [Path.Combine(root, "node_modules", "@anthropic-ai", package, "claude.exe"),
                       Path.Combine(npm, "node_modules", "@anthropic-ai", package, "claude.exe")]
                    : [Path.Combine(root, "node_modules", "@openai", package, "vendor", target, "bin", "codex.exe"),
                       Path.Combine(root, "node_modules", "@openai", package, "vendor", target, "codex", "codex.exe"),
                       Path.Combine(npm, "node_modules", "@openai", package, "vendor", target, "bin", "codex.exe"),
                       Path.Combine(root, "vendor", target, "bin", "codex.exe"),
                       Path.Combine(root, "vendor", target, "codex", "codex.exe")];
                foreach (string candidate in candidates)
                    if (File.Exists(candidate)) return new(candidate, login);
            }
        }
        string? node = paths.Select(directory => Path.Combine(directory, "node.exe")).FirstOrDefault(File.Exists);
        foreach (string npm in node is null ? [] : npmDirectories)
        {
            string script = claude
                ? Path.Combine(npm, "node_modules", "@anthropic-ai", "claude-code", "cli.js")
                : Path.Combine(npm, "node_modules", "@openai", "codex", "bin", "codex.js");
            if (File.Exists(script)) return new(node!, new[] { script }.Concat(login).ToArray());
        }
        return !claude && local is not null && CodexInApp(Path.Combine(local, "OpenAI", "Codex", "bin")) is { } inside ? new(inside, login) : null;
    }

    /// <summary>The Codex desktop app keeps its program in a folder named after the build (<c>bin\&lt;build&gt;\codex.exe</c>): the newest one.</summary>
    private static string? CodexInApp(string root)
    {
        try
        {
            return !Directory.Exists(root) ? null : new DirectoryInfo(root).EnumerateDirectories().Select(build => new FileInfo(Path.Combine(build.FullName, "codex.exe")))
                .Where(file => file.Exists).OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static string? CanonicalDirectory(string path)
    {
        try
        {
            path = path.Trim().Trim('"');
            return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    internal static ProcessStartInfo CreateStartInfo(LoginCommand command, string home)
    {
        var info = new ProcessStartInfo(command.FileName)
        {
            WorkingDirectory = home,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in command.Arguments) info.ArgumentList.Add(argument);
        return info;
    }

    public Task<bool> RunAsync(bool claude, Action<Uri>? onLoginUrl, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var command = FindCommand(claude) ?? throw new InvalidOperationException(
            (claude ? "Claude Code" : "Codex CLI") + Lang.T("가 설치되어 있지 않습니다. 공식 설치 안내: ", " is not installed. Official install guide: ") + InstallationUrl(claude));
        return RunCommandAsync(command, onLoginUrl, cancellation);
    }

    public Task<bool> RunAsync(ServiceKind kind, Action<Uri>? onLoginUrl, CancellationToken cancellation)
    {
        if (kind == ServiceKind.Gemini) return RunGeminiAsync(cancellation);
        if (kind != ServiceKind.Antigravity) return RunAsync(kind == ServiceKind.Claude, onLoginUrl, cancellation);
        cancellation.ThrowIfCancellationRequested();
        var command = FindAntigravityCommand() ?? throw new InvalidOperationException(Lang.T("Antigravity CLI가 설치되어 있지 않습니다. 공식 설치 안내: ", "Antigravity CLI is not installed. Official install guide: ") + InstallationUrl(kind));
        return RunCommandAsync(command, onLoginUrl, cancellation);
    }

    /// <summary>A browser window of its own; done when the user closes it. The next browser is tried when one does not start.</summary>
    private async Task<bool> RunGeminiAsync(CancellationToken cancellation)
    {
        var commands = GeminiWeb.Shared.LoginCommands();
        for (int index = 0; index < commands.Count; index++)
        {
            bool prepared = false;
            try
            {
                commands[index].Prepare();
                prepared = true;
                await RunCommandAsync(commands[index].Command, null, cancellation, minutes: 10).ConfigureAwait(false);
                return true;
            }
            catch (InvalidOperationException error) when (prepared && error.InnerException is Win32Exception && index + 1 < commands.Count) { }
        }
        return false;
    }

    internal async Task<bool> RunCommandAsync(LoginCommand command, Action<Uri>? onLoginUrl, CancellationToken cancellation, int minutes = 5)
    {
        cancellation.ThrowIfCancellationRequested();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        operation.CancelAfter(TimeSpan.FromMinutes(minutes));
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var process = new Process { StartInfo = command.Window
            ? new ProcessStartInfo(command.FileName, command.Arguments) { WorkingDirectory = home, UseShellExecute = true } : CreateStartInfo(command, home) };
        bool started = false;
        Task stdout = Task.CompletedTask, stderr = Task.CompletedTask;
        try
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (runningCancellation is not null) throw new InvalidOperationException(Lang.T("이미 공식 로그인을 진행 중입니다.", "An official sign-in is already running."));
                cancellation.ThrowIfCancellationRequested();
                runningCancellation = operation;
                running = process;
                started = process.Start();
                if (!started) throw new InvalidOperationException(Lang.T("공식 로그인 프로그램을 시작할 수 없습니다.", "Cannot start the official sign-in program."));
            }
            using var registration = operation.Token.Register(() => StopOwnedProcess(process));
            // Leave stdin open and untouched until the login process exits.
            var observed = new HashSet<string>(StringComparer.Ordinal);
            object callbackGate = new();
            void Observe(Uri uri)
            {
                lock (callbackGate)
                {
                    if (operation.IsCancellationRequested || !observed.Add(uri.AbsoluteUri)) return;
                    try { onLoginUrl?.Invoke(uri); }
                    catch { /* Callback failures must not expose CLI output or interrupt pipe draining. */ }
                }
            }
            if (!command.Window)
            {
                stdout = DrainAsync(process.StandardOutput, Observe, operation.Token);
                stderr = DrainAsync(process.StandardError, Observe, operation.Token);
            }
            await process.WaitForExitAsync(operation.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            operation.Token.ThrowIfCancellationRequested();
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            StopOwnedProcess(process);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (cancellation.IsCancellationRequested || IsDisposed()) throw new OperationCanceledException(operation.Token);
            throw new InvalidOperationException(Lang.T($"공식 로그인 제한 시간 {minutes}분이 지났습니다. 다시 연결하세요.", $"The {minutes}-minute sign-in time limit passed. Connect again."));
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(Lang.T("공식 로그인 프로그램을 실행할 수 없습니다. 설치 상태를 확인하세요.", "Cannot run the official sign-in program. Check the installation."), error);
        }
        finally
        {
            operation.Cancel();
            if (started)
            {
                StopOwnedProcess(process);
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await process.WaitForExitAsync(cleanup.Token).ConfigureAwait(false); }
                catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or Win32Exception) { }
            }
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            lock (gate)
            {
                if (ReferenceEquals(running, process))
                {
                    running = null;
                    runningCancellation = null;
                }
            }
        }
    }

    // Parse only complete, bounded URL tokens; never retain or return raw CLI output.
    internal static Uri? ParseLoginUrl(string text)
    {
        text = text.TrimStart('(', '[', '{').TrimEnd(')', ']', '}', ',', '.', ';');
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return null;
        if (uri.Host != "auth.openai.com" && uri.Host != "claude.ai" && uri.Host != "claude.com" && uri.Host != "console.anthropic.com") return null;
        return uri.AbsolutePath.EndsWith("/authorize", StringComparison.OrdinalIgnoreCase) ? uri : null;
    }

    private static async Task DrainAsync(StreamReader reader, Action<Uri> observe, CancellationToken cancellation)
    {
        char[] buffer = new char[1024];
        var token = new StringBuilder();
        bool oversized = false;
        int escape = 0;
        void CompleteToken()
        {
            if (!oversized && ParseLoginUrl(token.ToString()) is { } uri) observe(uri);
            token.Clear();
            oversized = false;
        }
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    char character = buffer[i];
                    if (escape == 1) { escape = character == '[' ? 2 : character == ']' ? 3 : 0; continue; }
                    if (escape == 2) { if (character is >= '@' and <= '~') escape = 0; continue; }
                    if (escape == 3) { if (character == '\a') escape = 0; else if (character == '\x1b') escape = 4; continue; }
                    if (escape == 4) { escape = character == '\\' ? 0 : 3; continue; }
                    if (character == '\x1b') { CompleteToken(); escape = 1; continue; }
                    if (char.IsWhiteSpace(character) || char.IsControl(character) || character is '"' or '\'' or '<' or '>') CompleteToken();
                    else if (!oversized)
                    {
                        if (token.Length < 16384) token.Append(character);
                        else { oversized = true; token.Clear(); }
                    }
                }
                Array.Clear(buffer);
            }
            CompleteToken();
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
        finally { Array.Clear(buffer); token.Clear(); }
    }

    private bool IsDisposed() { lock (gate) return disposed; }

    private static void StopOwnedProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            runningCancellation?.Cancel();
            if (running is not null) StopOwnedProcess(running);
        }
    }
}
