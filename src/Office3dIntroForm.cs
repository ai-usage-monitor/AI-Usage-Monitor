namespace UsageMonitor;

/// <summary>3D 사무실 소개와 설치. "3D 설치"를 누르기 전에는 아무것도 받지 않는다.</summary>
internal sealed class Office3dIntroForm : Form
{
    internal enum Stage { Intro, Downloading, Installing, Done, Failed }

    private static readonly Color Accent = Color.FromArgb(217, 130, 59);
    private readonly Office3dInstaller installer;
    private readonly Action open;
    private readonly Action installed;
    private readonly Font body = new("맑은 고딕", 10), strong = new("맑은 고딕", 10, FontStyle.Bold), title = new("맑은 고딕", 14, FontStyle.Bold), small = new("맑은 고딕", 9);
    private readonly Image picture;
    private readonly Label status, detail;
    private readonly Panel track, fill;
    private readonly Button secondary, primary;
    private CancellationTokenSource? work;
    private double fraction;
    private string? failure;
    private readonly List<(Label Label, string Korean, string English)> texts = new();

    internal Stage Current { get; private set; }
    /// <summary>받거나 설치하는 중. 이때 모니터 자동 업데이트로 앱이 꺼지면 안 된다.</summary>
    internal bool Busy => Current is Stage.Downloading or Stage.Installing;

    internal Office3dIntroForm(Office3dInstaller installer, Action installed, Action open)
    {
        this.installer = installer; this.installed = installed; this.open = open;
        using (var stream = typeof(Office3dIntroForm).Assembly.GetManifestResourceStream("Office3dIntro.jpg")!)
        using (var source = Image.FromStream(stream)) picture = new Bitmap(source);
        Text = Title;
        Font = body;
        BackColor = Color.FromArgb(24, 24, 24);
        ForeColor = Color.FromArgb(232, 232, 232);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(640), S(648));

        Controls.Add(new PictureBox { Image = picture, SizeMode = PictureBoxSizeMode.Zoom, Bounds = Box(0, 0, 640, 336) });
        AddText("3D 사무실로도 볼 수 있어요", "See it as a 3D office too", title, ForeColor, 20, 350, 600, 30);
        AddText("지금 쓰는 작은 바는 그대로 두고, 에이전트가 일하는 모습을 3D로 봅니다.", "Keep this small bar, and watch your agents at work in 3D.", body, Color.FromArgb(196, 196, 196), 20, 382, 600, 24);
        AddRow("에이전트 상태", "Agent status", "입력, 읽기, 실행, 대기를 캐릭터 동작과 이름표로 표시", "Typing, reading, running, waiting: shown by motion and name tags", 416, 24);
        AddRow("사용량", "Usage", "5시간·주간 남은 양을 3D 화면에서도 표시", "5-hour and weekly amounts left, in the 3D view too", 442, 24);
        AddRow("미니모드", "Mini mode", "3D 창의 미니모드 버튼을 누르면 이 작은 바로 바뀌고, 바의 3D 버튼을 누르면 다시 3D로 열림",
            "The mini mode button in 3D switches to this bar; the bar's 3D button opens 3D again", 468, 44);
        status = AddText("", "", body, ForeColor, 20, 524, 600, 22);
        track = new Panel { Bounds = Box(20, 550, 600, 8), BackColor = Color.FromArgb(51, 51, 51), Visible = false };
        fill = new Panel { BackColor = Accent, Location = Point.Empty, Size = new Size(0, track.Height) };
        track.Controls.Add(fill);
        Controls.Add(track);
        detail = AddText("", "", small, Color.FromArgb(165, 165, 165), 20, 566, 600, 20);
        secondary = AddButton(410, 96, Color.FromArgb(42, 42, 42), ForeColor);
        primary = AddButton(514, 106, Accent, Color.FromArgb(27, 17, 8));
        primary.Font = strong;
        secondary.Click += (_, _) => { if (Current == Stage.Downloading) work?.Cancel(); else Close(); };
        primary.Click += async (_, _) => { if (Current == Stage.Done) { Close(); this.open(); } else await InstallAsync(); };
        // 설치 단계에서 창을 닫아도 설치는 끝까지 진행된다. 받는 중에 닫으면 취소한다.
        FormClosing += (_, _) => { if (Current == Stage.Downloading) work?.Cancel(); };
        ShowStage(Stage.Intro);
    }

    private static string Title => Lang.T("3D 사무실 소개", "About the 3D office");

    /// <summary>The language changed while the window is open; a download or installation goes on.</summary>
    internal void Retranslate()
    {
        if (IsDisposed) return;
        Text = Title;
        string progress = detail.Text;
        foreach (var (label, korean, english) in texts) label.Text = Lang.T(korean, english);
        ShowStage(Current, failure);
        if (Current == Stage.Downloading && fraction > 0) detail.Text = progress;
    }

    internal async Task InstallAsync()
    {
        if (Busy) return;
        work = new CancellationTokenSource();
        var cancellation = work;
        fraction = 0;
        ShowStage(Stage.Downloading);
        try
        {
            // 받기·해시 계산은 화면 스레드 밖에서 하고, 진행 표시만 화면 스레드로 돌아온다.
            var progress = new Progress<(long Received, long Total)>(ShowProgress);
            var installing = new Progress<bool>(_ => { if (Current == Stage.Downloading) ShowStage(Stage.Installing); });
            await Task.Run(() => installer.InstallAsync(progress, installing, cancellation.Token));
            Current = Stage.Done;
            installed();
            ShowStage(Stage.Done);
        }
        catch (OperationCanceledException) { ShowStage(Stage.Intro); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException
            or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            ShowStage(Stage.Failed, error is HttpRequestException ? Lang.T("인터넷 연결을 확인한 뒤 다시 시도하세요.", "Check your internet connection and try again.") : error.Message);
        }
        finally { work = null; cancellation.Dispose(); }
    }

    private void ShowProgress((long Received, long Total) value)
    {
        if (IsDisposed || Current != Stage.Downloading) return;
        fraction = value.Total <= 0 ? 0 : Math.Clamp(value.Received / (double)value.Total, 0, 1);
        fill.Width = (int)(track.Width * fraction);
        detail.Text = $"{value.Received / 1048576}MB / {value.Total / 1048576}MB";
    }

    private void ShowStage(Stage stage, string? error = null)
    {
        Current = stage;
        failure = error;
        if (IsDisposed) return;
        status.ForeColor = stage == Stage.Failed ? Color.FromArgb(255, 160, 140) : ForeColor;
        status.Text = stage switch
        {
            Stage.Intro => Lang.T("다운로드 약 354MB · 설치 후 약 700MB", "About 354 MB to download · 700 MB installed"),
            Stage.Downloading => Lang.T("3D 사무실을 받는 중", "Downloading the 3D office"),
            Stage.Installing => Lang.T("설치하는 중 (1분 정도 걸릴 수 있습니다)", "Installing (may take about a minute)"),
            Stage.Done => Lang.T("설치가 끝났습니다.", "Installed."),
            _ => Lang.T("설치하지 못했습니다.", "Could not install.")
        };
        detail.Text = stage switch
        {
            Stage.Intro => Lang.T("설치하지 않아도 지금 기능과 업데이트는 그대로 쓸 수 있습니다.", "Without it, everything here and updates keep working."),
            Stage.Downloading => Lang.T("연결하는 중", "Connecting…"),
            Stage.Failed => error ?? "",
            _ => ""
        };
        track.Visible = stage is Stage.Downloading or Stage.Installing;
        detail.Top = S(stage is Stage.Downloading or Stage.Installing ? 566 : 548);
        fill.Width = stage == Stage.Installing ? track.Width : (int)(track.Width * fraction);
        secondary.Text = stage switch { Stage.Intro => Lang.T("나중에", "Later"), Stage.Downloading => Lang.T("취소", "Cancel"), _ => Lang.T("닫기", "Close") };
        primary.Text = stage switch { Stage.Done => Lang.T("3D로 열기", "Open in 3D"), Stage.Failed => Lang.T("다시 시도", "Try again"), _ => Lang.T("3D 설치", "Install 3D") };
        primary.Visible = stage is not (Stage.Downloading or Stage.Installing);
        secondary.Left = S(stage is Stage.Downloading or Stage.Installing ? 524 : 410);
    }

    private int S(int value) => (int)Math.Round(value * DeviceDpi / 96f);
    private Rectangle Box(int x, int y, int width, int height) => new(S(x), S(y), S(width), S(height));

    private Label AddText(string korean, string english, Font font, Color color, int x, int y, int width, int height)
    {
        var label = new Label { Text = Lang.T(korean, english), Font = font, ForeColor = color, Bounds = Box(x, y, width, height), AutoSize = false, UseMnemonic = false };
        texts.Add((label, korean, english));
        Controls.Add(label);
        return label;
    }

    private void AddRow(string name, string englishName, string text, string englishText, int y, int height)
    {
        AddText(name, englishName, strong, Color.FromArgb(255, 201, 138), 20, y, 104, height);
        AddText(text, englishText, body, ForeColor, 126, y, 494, height);
    }

    private Button AddButton(int x, int width, Color back, Color fore)
    {
        var button = new Button { Bounds = Box(x, 600, width, 34), FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore };
        button.FlatAppearance.BorderColor = back == Accent ? Accent : Color.FromArgb(102, 102, 102);
        Controls.Add(button);
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { picture.Dispose(); body.Dispose(); strong.Dispose(); title.Dispose(); small.Dispose(); }
    }
}
