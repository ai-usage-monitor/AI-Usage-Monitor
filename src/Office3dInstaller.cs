using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UsageMonitor;

/// <summary>
/// 3D 사무실 앱 내려받기·설치. 3D 앱은 별도 저장소의 최신 릴리스에서 받는다(모니터 릴리스마다 330MB를 다시 올리지 않기 위함).
/// 설치 파일이 이 모니터 exe를 포함하므로 해시를 코드에 고정할 수 없다. 누를 때마다 릴리스 정보에서 주소·크기·SHA256을 읽는다.
/// </summary>
internal sealed class Office3dInstaller
{
    private const string RepositoryName = "ai-usage-monitor/Agent-Monitoring-3D";
    private const long MaximumSize = 1_000_000_000;
    // 받은 설치 파일 외에 풀린 앱(약 680MB)과 여유분이 필요하다.
    private const long InstalledSize = 800_000_000;
    private readonly HttpClient http;
    private readonly Func<string, CancellationToken, Task<int>> run;

    internal Office3dInstaller(HttpClient? http = null, Func<string, CancellationToken, Task<int>>? run = null)
    {
        this.http = http ?? AppUpdater.Http;
        this.run = run ?? RunSilentlyAsync;
    }

    internal static UpdateRelease ParseRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("tag_name", out var tagValue) && tagValue.ValueKind == JsonValueKind.String &&
            root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            string tag = tagValue.GetString()!;
            if (Regex.IsMatch(tag, @"\Av(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)\z") && Version.TryParse(tag[1..], out var version))
            {
                string assetName = $"AgentMonitoring3D-Setup-{tag[1..]}.exe";
                string expectedUrl = $"https://github.com/{RepositoryName}/releases/download/{tag}/{assetName}";
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var name) || name.GetString() != assetName ||
                        !asset.TryGetProperty("state", out var state) || state.GetString() != "uploaded" ||
                        !asset.TryGetProperty("size", out var sizeValue) || !sizeValue.TryGetInt64(out long size) || size <= 0 || size > MaximumSize ||
                        !asset.TryGetProperty("browser_download_url", out var url) || url.GetString() != expectedUrl ||
                        !asset.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String) continue;
                    if (Regex.IsMatch(digest.GetString()!, @"\Asha256:[0-9a-fA-F]{64}\z"))
                        return new UpdateRelease(version, new Uri(expectedUrl), digest.GetString()![7..], size);
                }
            }
        }
        throw new InvalidDataException(Lang.T("3D 설치 파일 정보를 확인할 수 없습니다. 잠시 후 다시 시도하세요.", "Cannot check the 3D installer information. Try again later."));
    }

    internal async Task<UpdateRelease> FindAsync(CancellationToken cancellation)
    {
        string? json = await AppUpdater.GetReleaseJsonAsync(http, $"https://api.github.com/repos/{RepositoryName}/releases/latest", cancellation);
        return json is null ? throw new InvalidDataException(Lang.T("아직 공개된 3D 설치 파일이 없습니다.", "No 3D installer has been published yet.")) : ParseRelease(json);
    }

    /// <summary>찾기 → 받기(진행률) → 크기·SHA256 확인 → 조용히 설치. 받은 파일은 성공·실패·취소 모두 지운다.</summary>
    internal async Task InstallAsync(IProgress<(long Received, long Total)>? progress, IProgress<bool>? installing, CancellationToken cancellation)
    {
        var release = await FindAsync(cancellation);
        string stage = Path.Combine(Path.GetTempPath(), "AIUsageMonitor-3d-" + Guid.NewGuid().ToString("N"));
        EnsureSpace(stage, release.Size);
        Directory.CreateDirectory(stage);
        try
        {
            string setup = Path.Combine(stage, "AgentMonitoring3D-Setup.exe");
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromHours(1));
                long reported = 0;
                try
                {
                    await AppUpdater.DownloadAsync(http, release, setup, timeout.Token,
                        received =>
                        {
                            if (received - reported < 1048576 && received != release.Size) return;
                            reported = received;
                            progress?.Report((received, release.Size));
                        });
                }
                catch (InvalidDataException) { throw new InvalidDataException(Lang.T("받은 파일이 올바르지 않아 지웠습니다. 다시 시도하세요.", "The downloaded file was not valid and was deleted. Try again.")); }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new IOException(Lang.T("다운로드 시간이 너무 오래 걸려 중단했습니다.", "The download took too long and was stopped."));
                }
            }
            cancellation.ThrowIfCancellationRequested();
            installing?.Report(true);
            // 설치가 시작된 뒤에는 중간에 끊지 않는다(반쯤 풀린 설치를 남기지 않기 위함).
            int exitCode = await run(setup, CancellationToken.None);
            if (exitCode != 0) throw new InvalidOperationException(Lang.T($"설치를 끝내지 못했습니다. (코드 {exitCode})", $"The installation did not finish. (code {exitCode})"));
        }
        finally
        {
            try { Directory.Delete(stage, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void EnsureSpace(string stage, long download)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(stage))!).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return; }
        if (free < download + InstalledSize) throw new IOException(Lang.T("디스크 공간이 부족합니다. 1.2GB 이상 비운 뒤 다시 시도하세요.", "Not enough disk space. Free at least 1.2 GB and try again."));
    }

    // electron-builder의 사용자별 원클릭 설치: /S는 창 없이 설치하고, 끝난 뒤 앱을 켜지 않는다. 관리자 권한이 필요 없다.
    private static async Task<int> RunSilentlyAsync(string setup, CancellationToken cancellation)
    {
        using var process = Process.Start(new ProcessStartInfo(setup, "/S") { UseShellExecute = false })
            ?? throw new InvalidOperationException(Lang.T("설치 프로그램을 시작하지 못했습니다.", "Could not start the installer."));
        await process.WaitForExitAsync(cancellation);
        return process.ExitCode;
    }
}
