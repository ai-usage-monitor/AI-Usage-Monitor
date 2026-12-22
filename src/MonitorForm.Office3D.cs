using System.Diagnostics;

namespace UsageMonitor;

// 메뉴 칸 위쪽의 9번 버튼. 3D 사무실 앱이 있으면 ⤢: 3D 앱을 켜고 트레이로 숨는다.
// 없으면 "3D": 소개 창을 열고, 거기서 원할 때만 설치한다. 소개 창을 처음 열 때까지 깜빡인다.
internal sealed partial class MonitorForm
{
    internal const int Office3dButton = 9;
    private const long Office3dRecheckMilliseconds = 30_000;
    private string? office3dPath;
    private long office3dCheckedAt = long.MinValue;

    /// <summary>캐시된 결과만 쓴다. 다시 찾기는 그리기에서만 30초 간격으로 한다.</summary>
    internal bool Office3dAvailable => office3dPath is not null;
    internal bool Office3dButtonBlinks => !Office3dAvailable && !settings.Office3dIntroSeen;
    private Office3dIntroForm? office3dIntro;
    private bool Office3dInstalling => office3dIntro is { Busy: true };
    /// <summary>검사에서 설치된 3D 앱과 무관하게 두 상태를 확인하기 위한 자리.</summary>
    internal Func<string?> Office3dFinder = FindOffice3d;
    internal Office3dInstaller Office3dSetup = new();

    /// <summary>그리기 중에 호출. 30초가 지났으면 다시 찾고, 결과가 바뀌었으면 전체를 다시 그린다.</summary>
    private void RefreshOffice3dPath()
    {
        long now = Environment.TickCount64;
        if (office3dCheckedAt != long.MinValue && now - office3dCheckedAt < Office3dRecheckMilliseconds) return;
        office3dCheckedAt = now;
        string? found = Office3dFinder();
        if (string.Equals(found, office3dPath, StringComparison.OrdinalIgnoreCase)) return;
        office3dPath = found;
        hoverPart = -1;
        BeginInvoke(new Action(() => Invalidate()));
    }

    // 단계마다 따로 실패를 삼킨다. 경로 파일이 잠겨 있거나 한 폴더를 못 읽어도 다음 방법으로 넘어간다.
    internal static string? FindOffice3d() => Attempt(FromPathFile) ?? Attempt(FromBundledFolder) ?? Attempt(FromLocalPrograms);

    private static string? Attempt(Func<string?> find)
    {
        try { return find(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { return null; }
    }

    // 1) 3D 앱이 시작할 때마다 기록하는 경로 파일
    private static string? FromPathFile()
    {
        string pathFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgentMonitoring", "office3d-path.txt");
        if (!File.Exists(pathFile)) return null;
        string? line = File.ReadLines(pathFile).FirstOrDefault()?.Trim().Trim('"');
        return !string.IsNullOrEmpty(line) && File.Exists(line) ? Path.GetFullPath(line) : null;
    }

    // 2) 모니터가 <3D 설치>/resources/monitor/ 안에서 실행된 경우
    private static string? FromBundledFolder()
    {
        var own = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return own.Name.Equals("monitor", StringComparison.OrdinalIgnoreCase) && own.Parent is { } resources &&
            resources.Name.Equals("resources", StringComparison.OrdinalIgnoreCase) && resources.Parent is { } install
            ? Office3dExe(install.FullName) : null;
    }

    // 3) %LOCALAPPDATA%/Programs/*/ 중 resources/office3d 폴더가 있는 곳
    private static string? FromLocalPrograms()
    {
        string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        if (!Directory.Exists(programs)) return null;
        foreach (string folder in Directory.EnumerateDirectories(programs))
            if (Attempt(() => Directory.Exists(Path.Combine(folder, "resources", "office3d")) ? Office3dExe(folder) : null) is { } installed) return installed;
        return null;
    }

    private static string? Office3dExe(string folder) => Directory.EnumerateFiles(folder, "*.exe")
        .Where(file => Path.GetFileName(file).Contains("3D", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetFileName(file).StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase))
        .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    private void RecheckOffice3d()
    {
        office3dCheckedAt = long.MinValue;
        hoverPart = -1;
        if (!IsDisposed) Invalidate();
    }

    private void UseOffice3dButton()
    {
        if (Office3dAvailable) OpenOffice3d();
        else ShowOffice3dIntro();
    }

    internal void ShowOffice3dIntro()
    {
        if (!settings.Office3dIntroSeen)
        {
            settings.Office3dIntroSeen = true;
            try { if (liveAnimation) settings.Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // 저장 실패: 다음 실행에서 다시 깜빡일 뿐이다.
            Invalidate();
        }
        if (office3dIntro is { IsDisposed: false }) { office3dIntro.Activate(); return; }
        if (Office3dInstalling) return; // 창은 닫혔지만 설치가 아직 끝나지 않았다.
        office3dIntro = new Office3dIntroForm(Office3dSetup, RecheckOffice3d, () => { office3dPath = Office3dFinder(); OpenOffice3d(); }) { TopMost = TopMost };
        office3dIntro.Show(this);
    }

    private void OpenOffice3d()
    {
        if (office3dPath is not { } exe) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe, "--from-mini")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!
            });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // 경로가 바뀌었으면 다음 그리기에서 다시 찾는다. 창은 숨기지 않는다.
            office3dPath = null;
            office3dCheckedAt = long.MinValue;
            hoverPart = -1;
            Invalidate();
            return;
        }
        HideToTray();
    }

    /// <summary>다른 인스턴스(예: 3D 앱의 --from-3d 실행)가 깨우면 트레이에서 복원하고 앞으로 가져온다.</summary>
    internal void ShowFromAnotherInstance()
    {
        if (IsDisposed) return;
        RestoreFromTray();
        SetForegroundWindow(Handle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
}
