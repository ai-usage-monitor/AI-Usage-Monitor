using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace UsageMonitor;

internal sealed class ConnectionForm : Form
{
    private sealed class RefreshButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = Width / 2f, y = Height / 2f;
            using var pen = new Pen(Enabled ? Color.FromArgb(230, 235, 241) : Color.FromArgb(144, 157, 170), 1.8f)
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawArc(pen, x - 8, y - 8, 16, 16, 45, 285);
            g.DrawLines(pen, new[] { new PointF(x + 7, y - 10), new PointF(x + 7, y - 4), new PointF(x + 1, y - 4) });
        }
    }
    private sealed class ConnectButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            e.Graphics.Clear(BackColor);
            using var border = new Pen(Color.FromArgb(80, 80, 80));
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.FromArgb(180, 180, 180),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private readonly ToolTip limits = new() { AutoPopDelay = 20000 };
    private readonly Font bodyFont = new("맑은 고딕", 10, FontStyle.Regular);
    private readonly UsageSource[] sources;
    private readonly CheckBox[] toggles;
    private readonly Label[] statuses;
    private readonly Button[] connectButtons;
    private readonly Button[] refreshButtons;
    private readonly TableLayoutPanel layout;
    private readonly RowStyle noticeRow = new(SizeType.Absolute, 0);
    private readonly Panel noticePanel = new() { Dock = DockStyle.Fill, Padding = new Padding(10), BackColor = Color.FromArgb(30, 30, 30), Visible = false };
    private readonly Label noticeTitle = new() { Dock = DockStyle.Top, Height = 24 };
    private readonly RichTextBox noticeContent = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, BorderStyle = BorderStyle.None,
        ScrollBars = RichTextBoxScrollBars.Vertical, BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(224, 224, 224)
    };
    private readonly Action<UsageSource, bool> setEnabled;
    private readonly Label outcome = new() { AutoSize = false, Dock = DockStyle.Fill };
    private readonly LinkLabel reopen = new() { Text = Lang.T("로그인 브라우저 다시 열기", "Reopen sign-in browser"), AutoSize = true, Visible = false };
    private readonly Button cancel = new() { Text = Lang.T("로그인 취소", "Cancel sign-in"), AutoSize = true, Visible = false };
    private readonly Button[] languageButtons = new Button[2];
    /// <summary>The window is not made again (language change) while this is true: closing it would cancel the sign-in.</summary>
    internal bool SigningIn => loginCancellation is not null;
    private CancellationTokenSource? loginCancellation;
    private OfficialLogin? login;
    private Uri? loginUrl;
    private UsageSource? connectingSource;
    private bool updating;
    internal event EventHandler? UpdateRequested;
    private readonly Button update = new() { Text = Lang.T("업데이트 확인", "Check for updates"), AutoSize = true, FlatStyle = FlatStyle.Flat };

    internal void SetUpdateStatus(string? status)
    {
        update.Enabled = status is null;
        update.Text = status ?? Lang.T("업데이트 확인", "Check for updates");
    }

    internal void SetReleaseNotice(UpdateNotice? notice)
    {
        int height = notice is null ? 0 : (int)Math.Round(190 * DeviceDpi / 96f);
        int difference = height - (int)noticeRow.Height;
        noticeRow.Height = height;
        noticePanel.Visible = notice is not null;
        noticeTitle.Text = notice is null ? "" : Lang.T("업데이트 " + notice.VersionText + " · 변경 내용", "Update " + notice.VersionText + " · what's new");
        noticeContent.Text = notice is null ? "" : string.IsNullOrWhiteSpace(notice.Notes) ? Lang.T("이 버전의 변경 내용이 등록되지 않았습니다.", "No notes were published for this version.") :
            System.Text.RegularExpressions.Regex.Replace(notice.Notes, @"(?m)^#{1,6}\s+", "").Replace("**", "");
        if (difference != 0)
        {
            MinimumSize = Size.Empty;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + difference);
            MinimumSize = Size;
            if (IsHandleCreated)
            {
                var work = Screen.FromControl(this).WorkingArea;
                Location = new Point(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width)),
                    Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height)));
            }
        }
    }

    internal ConnectionForm(UsageSource codex, UsageSource claude, Action<UsageSource, bool> setEnabled)
        : this(new[] { codex, claude }, setEnabled) { }

    internal ConnectionForm(IEnumerable<UsageSource> sources, Action<UsageSource, bool> setEnabled, Action<bool>? chooseLanguage = null)
    {
        this.sources = sources.ToArray();
        toggles = new CheckBox[this.sources.Length];
        statuses = new Label[this.sources.Length];
        connectButtons = new Button[this.sources.Length];
        refreshButtons = new Button[this.sources.Length];
        this.setEnabled = setEnabled;
        Text = Lang.T("정보", "Info");
        Font = bodyFont;
        BackColor = Color.FromArgb(24, 24, 24);
        ForeColor = Color.FromArgb(232, 232, 232);
        ClientSize = new Size(690, 184 + this.sources.Length * 62);
        MinimumSize = ClientSize;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;

        layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 4, RowCount = this.sources.Length + 4 };
        // Account rows ("Claude · <account>") need a wider first column than plain service names.
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, this.sources.Any(source => source.AccountLabel is not null || source.AccountKey is not null) ? 160 : 115));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        foreach (var _ in this.sources) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(noticeRow);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        var intro = new Label { Text = Lang.T("아이콘 클릭하면 연결 새로고침\n구름 Claude · 펼친 책 Codex · 새 두 마리 Gemini · 우주인 Antigravity",
            "Click a service icon to refresh it\nCloud Claude · Book Codex · Birds Gemini · Astronaut Antigravity"), Dock = DockStyle.Fill, AutoSize = false };
        layout.Controls.Add(intro, 0, 0);
        layout.SetColumnSpan(intro, 2);
        // The two names stay in their own language. Right to left: English is added first.
        var languages = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
        foreach (var (english, name) in new[] { (true, "English"), (false, "한국어") })
        {
            bool current = Lang.English == english;
            var button = new Button { Text = name, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = new Padding(6, 0, 6, 0), FlatStyle = FlatStyle.Flat,
                BackColor = current ? Color.FromArgb(51, 81, 72) : Color.FromArgb(45, 45, 45), ForeColor = current ? Color.FromArgb(160, 224, 194) : ForeColor, UseVisualStyleBackColor = false,
                AccessibleDescription = current ? Lang.T("현재 언어", "Current language") : null };
            button.FlatAppearance.BorderColor = current ? Color.FromArgb(112, 181, 156) : Color.FromArgb(80, 80, 80);
            button.Click += (_, _) => { if (!current) chooseLanguage?.Invoke(english); };
            languageButtons[english ? 1 : 0] = button;
            languages.Controls.Add(button);
        }
        layout.Controls.Add(languages, 2, 0);
        layout.SetColumnSpan(languages, 2);
        for (int index = 0; index < this.sources.Length; index++)
        {
            int selected = index;
            var source = this.sources[index];
            toggles[index] = new CheckBox { Text = Lang.Show(source.DisplayName), AutoSize = true, Checked = source.Enabled, Anchor = AnchorStyles.Left };
            if (source.AccountKey is not null)
            {
                // Account names vary in length; keep them inside the column with an ellipsis.
                toggles[index].AutoSize = false;
                toggles[index].AutoEllipsis = true;
                toggles[index].Dock = DockStyle.Fill;
            }
            toggles[index].CheckedChanged += (_, _) =>
            {
                if (updating) return;
                this.setEnabled(source, toggles[selected].Checked);
                RefreshRows();
            };
            statuses[index] = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(0, 0, 6, 0) };
            connectButtons[index] = new ConnectButton { Text = Lang.T("브라우저 로그인", "Sign in"), Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 12), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(45, 45, 45), UseVisualStyleBackColor = false };
            connectButtons[index].Click += async (_, _) => { if (source.NeedsCli) CopyCliText(source); else await ConnectAsync(source); };
            refreshButtons[index] = new RefreshButton { AccessibleName = RefreshName(source), AccessibleDescription = Lang.T("연결 새로고침", "Refresh connection"), Dock = DockStyle.Fill, Margin = new Padding(6, 12, 0, 12), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(45, 45, 45), UseVisualStyleBackColor = false };
            refreshButtons[index].Click += async (_, _) => await source.RefreshAsync();
            connectButtons[index].FlatAppearance.BorderColor = refreshButtons[index].FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
            layout.Controls.Add(toggles[index], 0, index + 1);
            layout.Controls.Add(statuses[index], 1, index + 1);
            layout.Controls.Add(connectButtons[index], 2, index + 1);
            layout.Controls.Add(refreshButtons[index], 3, index + 1);
            source.Changed += RefreshRows;
        }
        int noticeIndex = this.sources.Length + 1;
        noticePanel.Controls.Add(noticeContent);
        noticePanel.Controls.Add(noticeTitle);
        layout.Controls.Add(noticePanel, 0, noticeIndex);
        layout.SetColumnSpan(noticePanel, 4);
        int helpRow = noticeIndex + 1;
        layout.Controls.Add(outcome, 0, helpRow);
        layout.SetColumnSpan(outcome, 2);
        cancel.Dock = DockStyle.Fill;
        cancel.FlatStyle = FlatStyle.Flat;
        cancel.BackColor = Color.FromArgb(45, 45, 45);
        cancel.UseVisualStyleBackColor = false;
        cancel.Margin = new Padding(0, 4, 0, 10);
        layout.Controls.Add(cancel, 2, helpRow);
        layout.SetColumnSpan(cancel, 2);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        reopen.LinkColor = Color.FromArgb(125, 209, 238);
        reopen.ActiveLinkColor = Color.White;
        reopen.LinkClicked += (_, _) => { if (loginUrl is not null) OpenUrl(loginUrl); };
        cancel.Click += (_, _) => loginCancellation?.Cancel();
        footer.Controls.Add(reopen);
        update.BackColor = Color.FromArgb(45, 45, 45);
        update.UseVisualStyleBackColor = false;
        update.FlatAppearance.BorderColor = cancel.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
        update.Click += (_, _) => UpdateRequested?.Invoke(this, EventArgs.Empty);
        footer.Controls.Add(update);
        layout.Controls.Add(footer, 0, helpRow + 1);
        layout.SetColumnSpan(footer, 4);
        Controls.Add(layout);
        RefreshRows();
    }

    private static string RefreshName(UsageSource source) => Lang.T(source.DisplayName + " 새로고침", "Refresh " + Lang.Show(source.DisplayName));

    private void RefreshRows()
    {
        if (IsDisposed || Disposing) return;
        updating = true;
        for (int index = 0; index < sources.Length; index++)
        {
            var source = sources[index];
            toggles[index].Checked = source.Enabled;
            toggles[index].Text = Lang.Show(source.DisplayName);
            refreshButtons[index].AccessibleName = RefreshName(source);
            connectButtons[index].Enabled = loginCancellation is null && source.Enabled && !source.Refreshing;
            refreshButtons[index].Enabled = loginCancellation is null && source.Enabled && !source.Refreshing;
            connectButtons[index].Text = source.NeedsCli ? source.CliOutdated ? Lang.T("업데이트 글 복사", "Copy update text") : Lang.T("설치 글 복사", "Copy install text")
                : SignedInGemini(source) ? Lang.T("로그아웃", "Sign out") : Lang.T("브라우저 로그인", "Sign in");
            statuses[index].Text = source.Refreshing ? Lang.T("로그인·사용량 확인 중…", "Checking sign-in and usage…") : Lang.Show(source.Status);
            if (source.Claude && !source.Refreshing && source.Data?.PlanLabel is null && source.Detail is not null)
                statuses[index].Text += " · " + Lang.Show(source.Detail);
            string details = MonitorForm.LimitDetails(source.Data);
            if (limits.GetToolTip(statuses[index]) != details) limits.SetToolTip(statuses[index], details);
            statuses[index].AccessibleDescription = details.Length == 0 ? null : details;
        }
        foreach (var button in languageButtons) button.Enabled = !SigningIn;
        updating = false;
        if (connectingSource is { Enabled: false }) loginCancellation?.Cancel();
    }

    /// <summary>Gemini's sign-in is this app's own browser folder (GeminiWeb.cs), so it can be deleted here.</summary>
    private static bool SignedInGemini(UsageSource source) => source.Gemini && source.Data is not null;

    private async Task SignOutGeminiAsync(UsageSource source)
    {
        bool gone = await Task.Run(GeminiWeb.Shared.SignOut);
        if (gone) { source.AccountChanged(); await source.TickAsync(true); }
        if (!IsDisposed) outcome.Text = gone ? Lang.T("로그아웃했습니다. 이 PC에 저장한 로그인도 지웠습니다.", "Signed out. The sign-in saved on this PC was deleted.")
            : Lang.T("지금은 로그아웃할 수 없습니다. 잠시 뒤 다시 눌러 주세요.", "Cannot sign out right now. Try again in a moment.");
    }

    /// <summary>For people who only use the app: paste this into Claude or Codex and it installs the CLI. Same text as the 3D office.</summary>
    internal static string CliText(ServiceKind kind, bool update)
    {
        bool claude = kind == ServiceKind.Claude, antigravity = kind == ServiceKind.Antigravity;
        if (claude && update) return Lang.T("이 Windows PC의 Claude Code CLI를 업데이트해 줘. PowerShell에서 claude update를 실행하고, claude --version으로 확인한 버전을 알려 줘.",
            "Please update the Claude Code CLI on this Windows PC. Run claude update in PowerShell, check with claude --version and tell me the version.");
        if (antigravity && update) return Lang.T("이 Windows PC의 Antigravity CLI를 업데이트해 줘. PowerShell에서 agy update를 실행하고, agy --version으로 확인한 버전을 알려 줘.",
            "Please update the Antigravity CLI on this Windows PC. Run agy update in PowerShell, check with agy --version and tell me the version.");
        string name = claude ? "Claude Code CLI" : antigravity ? "Antigravity CLI" : "Codex CLI", check = claude ? "claude --version" : antigravity ? "agy --version" : "codex --version";
        string install = claude ? "irm https://claude.ai/install.ps1 | iex" : antigravity ? "irm https://antigravity.google/cli/install.ps1 | iex" : "powershell -ExecutionPolicy ByPass -c \"irm https://chatgpt.com/codex/install.ps1 | iex\"";
        if (update) return Lang.T($"이 Windows PC의 {name}를 업데이트해 줘. PowerShell에서 공식 설치 명령을 다시 실행하고({install}), 새 PowerShell 창에서 {check} 로 확인한 버전을 알려 줘.",
            $"Please update {name} on this Windows PC. Run the official install command again in PowerShell ({install}), then run {check} in a new PowerShell window and tell me the version.");
        return Lang.T($"이 Windows PC에 {name}를 설치해 줘.\r\n1. PowerShell에서 {check} 를 실행해서 이미 있는지 확인해 줘. 있으면 버전만 알려 주고 끝내 줘.\r\n" +
            $"2. 없으면 공식 설치 명령을 실행해 줘: {install}\r\n3. 새 PowerShell 창에서 {check} 로 설치됐는지 확인해 줘.\r\n로그인은 내가 직접 할게.",
            $"Please install {name} on this Windows PC.\r\n1. Run {check} in PowerShell to see whether it is already installed. If it is, just tell me the version and stop.\r\n" +
            $"2. If not, run the official install command: {install}\r\n3. Run {check} in a new PowerShell window to confirm it was installed.\r\nI will sign in myself.");
    }

    private void CopyCliText(UsageSource source)
    {
        try
        {
            Clipboard.SetText(CliText(source.Kind, source.CliOutdated));
            outcome.Text = Lang.T("복사했습니다. Claude나 Codex에 붙여 넣으면 해 줍니다. 끝나면 옆의 새로고침을 누르세요.",
                "Copied. Paste it into Claude or Codex and it will do it. Then press refresh next to the service.");
        }
        catch (ExternalException) { outcome.Text = Lang.T("복사하지 못했습니다. 다시 눌러 주세요.", "Could not copy. Try again."); }
    }

    private async Task ConnectAsync(UsageSource source)
    {
        if (loginCancellation is not null || !source.Enabled) return;
        if (SignedInGemini(source)) { await SignOutGeminiAsync(source); return; }
        if (!OfficialLogin.IsAvailable(source.Kind))
        {
            outcome.Text = source.Gemini ? Lang.T("Edge나 Chrome이 필요합니다. 로그인 창이 이미 열려 있으면 그 창을 닫아 주세요.", "Edge or Chrome is needed. If a sign-in window is already open, close it.")
                : Lang.T(source.Name + " 로그인 도구가 없습니다. 공식 CLI 설치 후 다시 연결하세요.", source.Name + " sign-in tool not found. Install the official CLI, then connect again.");
            return;
        }
        using var cancellation = new CancellationTokenSource();
        using var client = new OfficialLogin();
        loginCancellation = cancellation;
        login = client;
        connectingSource = source;
        loginUrl = null;
        source.SetConnecting(true);
        cancel.Visible = true;
        outcome.Text = source.Gemini ? Lang.T("열린 브라우저 창에서 구글에 로그인하고, 사용량이 보이면 그 창을 닫아 주세요.", "Sign in to Google in the browser window, then close it once you see the usage.")
            : source.Antigravity ? Lang.T("열린 Antigravity 창과 브라우저에서 로그인을 완료해 주세요.", "Finish signing in in the Antigravity window and the browser.")
            : Lang.T("브라우저에서 로그인과 계정 연결을 완료해 주세요.", "Finish signing in and connecting your account in the browser.");
        RefreshRows();
        try
        {
            bool success = await client.RunAsync(source.Kind, url =>
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                try { BeginInvoke(() => { if (!IsDisposed && ReferenceEquals(loginCancellation, cancellation)) { loginUrl = url; reopen.Visible = true; } }); }
                catch (InvalidOperationException) { }
            }, cancellation.Token);
            source.SetConnecting(false);
            if (success && source.Enabled)
            {
                source.Reconnect();
                await source.TickAsync(true);
            }
            if (!IsDisposed) outcome.Text = success ? Lang.Show("로그인 절차 완료 · " + source.Status) : Lang.T("로그인이 완료되지 않았습니다. 다시 시도할 수 있습니다.", "Sign-in did not finish. You can try again.");
        }
        catch (OperationCanceledException) { if (!IsDisposed) outcome.Text = Lang.T("로그인을 취소했습니다.", "Sign-in canceled."); }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        { if (!IsDisposed) outcome.Text = error is InvalidOperationException ? Lang.Show(error.Message) : Lang.T("로그인 도구를 실행하지 못했습니다. 설치 상태를 확인해 주세요.", "Could not run the sign-in tool. Check the installation."); }
        finally
        {
            source.SetConnecting(false);
            loginCancellation = null;
            login = null;
            connectingSource = null;
            loginUrl = null;
            if (!IsDisposed)
            {
                cancel.Visible = false;
                reopen.Visible = false;
                RefreshRows();
            }
        }
    }

    private void OpenUrl(Uri url)
    {
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { outcome.Text = Lang.T("기본 브라우저를 열지 못했습니다. Windows의 기본 브라우저 설정을 확인해 주세요.", "Could not open the default browser. Check the default browser setting in Windows."); }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1, background = ColorTranslator.ToWin32(BackColor), text = ColorTranslator.ToWin32(ForeColor);
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(Handle, 35, ref background, sizeof(int));
        DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        loginCancellation?.Cancel();
        login?.Dispose();
        foreach (var source in sources) source.Changed -= RefreshRows;
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { bodyFont.Dispose(); limits.Dispose(); }
    }
}
