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

    internal Stage Current { get; private set; }
    /// <summary>받거나 설치하는 중. 이때 모니터 자동 업데이트로 앱이 꺼지면 안 된다.</summary>
    internal bool Busy => Current is Stage.Downloading or Stage.Installing;

    internal Office3dIntroForm(Office3dInstaller installer, Action installed, Action open)
    {
        this.installer = installer; this.installed = installed; this.open = open;
        using (var stream = typeof(Office3dIntroForm).Assembly.GetManifestResourceStream("Office3dIntro.jpg")!)
        using (var source = Image.FromStream(stream)) picture = new Bitmap(source);
        Text = "3D 사무실 소개";
        Font = body;
        BackColor = Color.FromArgb(24, 24, 24);
        ForeColor = Color.FromArgb(232, 232, 232);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(640), S(648));

        Controls.Add(new PictureBox { Image = picture, SizeMode = PictureBoxSizeMode.Zoom, Bounds = Box(0, 0, 640, 336) });
        AddText("3D 사무실로도 볼 수 있어요", title, ForeColor, 20, 350, 600, 30);
        AddText("지금 쓰는 작은 바는 그대로 두고, 에이전트가 일하는 모습을 3D로 봅니다.", body, Color.FromArgb(196, 196, 196), 20, 382, 600, 24);
        AddRow("에이전트 상태", "입력, 읽기, 실행, 대기를 캐릭터 동작과 이름표로 표시", 416, 24);
        AddRow("사용량", "5시간·주간 남은 양을 3D 화면에서도 표시", 442, 24);
        AddRow("미니모드", "3D 창의 미니모드 버튼을 누르면 이 작은 바로 바뀌고, 바의 화살표 버튼을 누르면 다시 3D로 열림", 468, 44);
        status = AddText("", body, ForeColor, 20, 524, 600, 22);
        track = new Panel { Bounds = Box(20, 550, 600, 8), BackColor = Color.FromArgb(51, 51, 51), Visible = false };
        fill = new Panel { BackColor = Accent, Location = Point.Empty, Size = new Size(0, track.Height) };
        track.Controls.Add(fill);
        Controls.Add(track);
        detail = AddText("", small, Color.FromArgb(165, 165, 165), 20, 566, 600, 20);
        secondary = AddButton(410, 96, Color.FromArgb(42, 42, 42), ForeColor);
        primary = AddButton(514, 106, Accent, Color.FromArgb(27, 17, 8));
        primary.Font = strong;
        secondary.Click += (_, _) => { if (Current == Stage.Downloading) work?.Cancel(); else Close(); };
        primary.Click += async (_, _) => { if (Current == Stage.Done) { Close(); this.open(); } else await InstallAsync(); };
        // 설치 단계에서 창을 닫아도 설치는 끝까지 진행된다. 받는 중에 닫으면 취소한다.
        FormClosing += (_, _) => { if (Current == Stage.Downloading) work?.Cancel(); };
        ShowStage(Stage.Intro);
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
            ShowStage(Stage.Failed, error is HttpRequestException ? "인터넷 연결을 확인한 뒤 다시 시도하세요." : error.Message);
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
        if (IsDisposed) return;
        status.ForeColor = stage == Stage.Failed ? Color.FromArgb(255, 160, 140) : ForeColor;
        status.Text = stage switch
        {
            Stage.Intro => "다운로드 약 330MB · 설치 후 약 680MB",
            Stage.Downloading => "3D 사무실을 받는 중",
            Stage.Installing => "설치하는 중 (1분 정도 걸릴 수 있습니다)",
            Stage.Done => "설치가 끝났습니다.",
            _ => "설치하지 못했습니다."
        };
        detail.Text = stage switch
        {
            Stage.Intro => "설치하지 않아도 지금 기능과 업데이트는 그대로 쓸 수 있습니다.",
            Stage.Downloading => "연결하는 중",
            Stage.Failed => error ?? "",
            _ => ""
        };
        track.Visible = stage is Stage.Downloading or Stage.Installing;
        detail.Top = S(stage is Stage.Downloading or Stage.Installing ? 566 : 548);
        fill.Width = stage == Stage.Installing ? track.Width : (int)(track.Width * fraction);
        secondary.Text = stage switch { Stage.Intro => "나중에", Stage.Downloading => "취소", _ => "닫기" };
        primary.Text = stage switch { Stage.Done => "3D로 열기", Stage.Failed => "다시 시도", _ => "3D 설치" };
        primary.Visible = stage is not (Stage.Downloading or Stage.Installing);
        secondary.Left = S(stage is Stage.Downloading or Stage.Installing ? 524 : 410);
    }

    private int S(int value) => (int)Math.Round(value * DeviceDpi / 96f);
    private Rectangle Box(int x, int y, int width, int height) => new(S(x), S(y), S(width), S(height));

    private Label AddText(string text, Font font, Color color, int x, int y, int width, int height)
    {
        var label = new Label { Text = text, Font = font, ForeColor = color, Bounds = Box(x, y, width, height), AutoSize = false, UseMnemonic = false };
        Controls.Add(label);
        return label;
    }

    private void AddRow(string name, string text, int y, int height)
    {
        AddText(name, strong, Color.FromArgb(255, 201, 138), 20, y, 104, height);
        AddText(text, body, ForeColor, 126, y, 494, height);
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
