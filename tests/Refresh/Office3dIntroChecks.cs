using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using UsageMonitor;

internal static class Office3dIntroChecks
{
    private static readonly byte[] Setup = Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 7)).ToArray();

    internal static void Run(string directory, Action<bool, string> check, string? captures = null)
    {
        // Application.Run 안에서와 같이 진행 표시가 화면 스레드로 돌아오게 한다(DoEvents만으로는 설치되지 않음).
        var previous = SynchronizationContext.Current;
        bool autoInstall = WindowsFormsSynchronizationContext.AutoInstall;
        WindowsFormsSynchronizationContext.AutoInstall = false;
        // Dispose하면 이 스레드가 공유하는 연결 창까지 사라져 다음 검사가 실패하므로 그대로 둔다.
        var context = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try { Check(directory, check, captures); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); WindowsFormsSynchronizationContext.AutoInstall = autoInstall; }
    }

    private static void Check(string directory, Action<bool, string> check, string? captures)
    {
        using var codex = new UsageSource(false);
        using var claude = new UsageSource(true);
        using var monitor = new MonitorForm(codex, claude, live: false, settings: new MonitorSettings { CodexEnabled = false, ClaudeEnabled = false }) { Opacity = 0 };
        string exe = Path.Combine(directory, "Agent Monitoring 3D.exe");
        string? found = null;
        var gate = new TaskCompletionSource<int>();
        string? ran = null; bool matched = false;
        var handler = new Handler();
        using var http = new HttpClient(handler);
        monitor.Office3dFinder = () => found;
        monitor.Office3dSetup = new Office3dInstaller(http, (file, _) => { ran = file; matched = File.ReadAllBytes(file).SequenceEqual(Setup); return gate.Task; });
        monitor.Show();
        Pump(() => false, 50);
        Paint(monitor);
        check(!monitor.Office3dAvailable && monitor.Office3dButtonBlinks, "3D 앱이 없으면 3D 버튼이 깜빡임");
        if (captures is not null) Save(monitor, captures, "0-바.png");
        Click(monitor);
        var form = monitor.OwnedForms.OfType<Office3dIntroForm>().Single();
        form.Opacity = 0;
        check(form.Current == Office3dIntroForm.Stage.Intro && handler.Calls == 0 && !monitor.Office3dButtonBlinks,
            "버튼을 누르면 소개만 열리고 아무것도 받지 않으며 깜빡임 종료");
        if (captures is not null) Save(form, captures, "1-소개.png");
        Button Find(string text) => form.Controls.OfType<Button>().Single(button => button.Text == text);
        Find("나중에").PerformClick();
        check(form.IsDisposed && handler.Calls == 0 && ran is null, "나중에를 누르면 내려받지 않고 닫힘");

        Click(monitor);
        form = monitor.OwnedForms.OfType<Office3dIntroForm>().Single();
        form.Opacity = 0;
        handler.Hold = new TaskCompletionSource();
        Find("3D 설치").PerformClick();
        Pump(() => handler.Calls >= 2 && form.Controls.OfType<Label>().Any(label => label.Text.StartsWith("1MB")), 5000);
        check(form.Current == Office3dIntroForm.Stage.Downloading && form.Busy, "설치를 누르면 내려받기 시작");
        if (captures is not null) Save(form, captures, "2-받는중.png");
        Find("취소").PerformClick();
        Pump(() => !form.Busy, 5000);
        check(form.Current == Office3dIntroForm.Stage.Intro && ran is null, "취소하면 설치하지 않고 소개로 돌아옴");

        handler.Hold = null; handler.Corrupt = true;
        Find("3D 설치").PerformClick();
        Pump(() => !form.Busy, 5000);
        check(form.Current == Office3dIntroForm.Stage.Failed && ran is null && Find("다시 시도").Visible, "변조된 파일은 실행하지 않고 다시 시도 표시");
        if (captures is not null) Save(form, captures, "4-실패.png");

        handler.Corrupt = false;
        Find("다시 시도").PerformClick();
        Pump(() => form.Current == Office3dIntroForm.Stage.Installing && matched, 5000);
        check(form.Current == Office3dIntroForm.Stage.Installing && matched, "크기와 SHA256이 맞는 파일만 설치 실행");
        found = exe; gate.SetResult(0);
        Pump(() => !form.Busy, 5000);
        Paint(monitor);
        check(form.Current == Office3dIntroForm.Stage.Done && monitor.Office3dAvailable && !File.Exists(ran), "설치가 끝나면 3D 열기 버튼으로 바뀌고 받은 파일 삭제");
        if (captures is not null) { Save(form, captures, "3-완료.png"); Save(monitor, captures, "5-바-설치후.png"); }
        form.Close();
        monitor.Close();
    }

    private static void Paint(Form form) { using var image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, form.ClientSize)); }
    private static void Save(Form form, string directory, string name)
    {
        using var image = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
        image.Save(Path.Combine(directory, name));
    }

    private static void Pump(Func<bool> done, int milliseconds)
    {
        long end = Environment.TickCount64 + milliseconds;
        while (!done() && Environment.TickCount64 < end) { Application.DoEvents(); Thread.Sleep(5); }
    }

    private static void Click(MonitorForm monitor)
    {
        var bounds = monitor.ButtonBounds(MonitorForm.Office3dButton);
        int x = (int)((bounds.X + bounds.Width / 2) * monitor.ClientSize.Width / monitor.DesignSize.Width);
        int y = (int)((bounds.Y + bounds.Height / 2) * monitor.ClientSize.Height / monitor.DesignSize.Height);
        MonitorForm.SendMessage(monitor.Handle, 0x201, (IntPtr)1, (IntPtr)((y << 16) | (x & 0xffff)));
        MonitorForm.SendMessage(monitor.Handle, 0x202, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xffff)));
        Application.DoEvents();
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal int Calls;
        internal bool Corrupt;
        internal TaskCompletionSource? Hold;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Calls++;
            const string repository = "ai-usage-monitor/Agent-Monitoring-3D";
            if (request.RequestUri!.AbsoluteUri == $"https://api.github.com/repos/{repository}/releases/latest")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = "v0.1.0", draft = false, prerelease = false,
                    assets = new[] { new { name = "AgentMonitoring3D-Setup-0.1.0.exe", state = "uploaded", size = Setup.Length,
                        browser_download_url = $"https://github.com/{repository}/releases/download/v0.1.0/AgentMonitoring3D-Setup-0.1.0.exe",
                        digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Setup)) } }
                })) });
            var bytes = Corrupt ? Setup.Select(value => (byte)(value ^ 1)).ToArray() : Setup;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Slow(bytes, Hold)) });
        }
    }

    /// <summary>Hold가 있으면 절반만 주고 취소될 때까지 멈추는 스트림.</summary>
    private sealed class Slow(byte[] bytes, TaskCompletionSource? hold) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
        {
            if (hold is not null && Position > Length / 2) await hold.Task.WaitAsync(cancellation);
            return await base.ReadAsync(buffer, cancellation);
        }
    }
}
