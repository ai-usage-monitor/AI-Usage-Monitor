using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using UsageMonitor;

/// <summary>Official CLI questions, their texts, the polling rules and the Claude accounts. Made-up programs and folders only; --live asks the real CLIs.</summary>
internal static class Program
{
    private static int failed, passed;

    private static void Check(bool value, string name)
    {
        if (value) passed++; else failed++;
        Console.WriteLine((value ? "PASS " : "FAIL ") + name);
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.SequenceEqual(new[] { "--live" })) return await LiveAsync();
        if (args.SequenceEqual(new[] { "--live-gemini" }))
        {
            using var gemini = new UsageSource(ServiceKind.Gemini);
            var clock = Stopwatch.StartNew();
            await gemini.TickAsync(true);
            Console.WriteLine($"Gemini: {gemini.Status} 5h={gemini.Data?.FiveHour?.Used} week={gemini.Data?.Weekly?.Used} reset={gemini.Data?.FiveHour?.Reset?.ToLocalTime():MM-dd HH:mm}/{gemini.Data?.Weekly?.Reset?.ToLocalTime():MM-dd HH:mm} {clock.ElapsedMilliseconds} ms");
            return gemini.Failed ? 1 : 0;
        }
        string root = Path.Combine(Path.GetTempPath(), "AIUsageMonitor-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            CheckTexts();
            CheckNoLogos();
            var screen = new Thread(() => { CheckLanguage(Path.Combine(root, "language")); CheckMarks(); }); // controls need their own kind of thread
            screen.SetApartmentState(ApartmentState.STA);
            screen.Start();
            screen.Join();
            Check(UserIdle.Read() >= TimeSpan.Zero && UserIdle.Read() < TimeSpan.FromDays(50), "마지막 마우스·키보드 사용 뒤 지난 시간");
            UserIdle.Read = () => TimeSpan.Zero;
            CheckSchedule();
            await CheckLightAsync(Path.Combine(root, "light"));
            string app = Path.Combine(root, "local", "OpenAI", "Codex", "bin");
            foreach (var (build, days) in new[] { ("aaa", 3), ("bbb", 1), ("ccc", 2) })
            {
                Directory.CreateDirectory(Path.Combine(app, build));
                File.WriteAllText(Path.Combine(app, build, "codex.exe"), "");
                File.SetLastWriteTimeUtc(Path.Combine(app, build, "codex.exe"), DateTime.UtcNow.AddDays(-days));
            }
            Directory.CreateDirectory(Path.Combine(app, "zzz"));
            Check(OfficialLogin.FindCommand(false, [], root, Path.Combine(root, "roaming"), Path.Combine(root, "local"))?.FileName == Path.Combine(app, "bbb", "codex.exe") &&
                OfficialLogin.FindCommand(false, [], root, root, Path.Combine(root, "none")) is null, "Codex 데스크톱 앱만 있어도 그 안의 최신 프로그램을 사용");
            CheckAccounts(Path.Combine(root, "accounts"));
            await CheckSourceAsync(Path.Combine(root, "source"));
            await CheckProgramsAsync(Path.Combine(root, "programs"));
            await CheckGeminiAsync(Path.Combine(root, "제미나이 folder"));
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine($"RESULT passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Percentages only: no account name, address or path is printed.</summary>
    private static async Task<int> LiveAsync()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var (claudes, set) = ClaudeAccounts.CreateSources(ClaudeAccounts.Discover(home, Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")));
        using var accounts = set;
        using var codex = new UsageSource(false);
        using var antigravity = new UsageSource(ServiceKind.Antigravity);
        var sources = claudes.Prepend(codex).Append(antigravity).ToArray();
        await Task.WhenAll(sources.Select(source => source.TickAsync(true)));
        foreach (var source in sources)
            Console.WriteLine($"{source.Name} {source.AccountKey}: {source.Status} 5h={source.Data?.FiveHour?.Used} week={source.Data?.Weekly?.Used} " +
                $"model={source.Data?.ScopedWeekly.FirstOrDefault()?.Quota.Used} plan={source.Data?.PlanLabel} reset={source.Data?.FiveHour?.Reset?.ToLocalTime():MM-dd HH:mm}/{source.Data?.Weekly?.Reset?.ToLocalTime():MM-dd HH:mm}");
        await Task.Delay(3000);
        Console.WriteLine("own question seen as activity: codex=" + codex.HasActivity);
        bool ok = sources.All(source => !source.Failed);
        foreach (var source in claudes) source.Dispose();
        return ok ? 0 : 1;
    }

    /// <summary>Made-up page text and folders: no browser starts.</summary>
    private static async Task CheckGeminiAsync(string root)
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 23, 17, 0, 0, DateTimeKind.Local));
        DateTimeOffset At(int year, int month, int day, int hour, int minute) => new(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Local));
        const string page = "Gemini\nCANARY 99% 사용됨\n현재 사용량\ninfo\n12% 사용됨\n오후 8:19에 초기화\n주간 한도\n12월 29일 오후 5:19에 초기화\n3.5% 사용됨\n도움말";
        var data = GeminiWeb.Parse(page, now);
        Check(data is { FiveHour.Used: 12, Weekly.Used: 3.5 } && data.FiveHour!.Reset == At(2026, 12, 23, 20, 19) && data.Weekly!.Reset == At(2026, 12, 29, 17, 19), "Gemini 사용량 화면에서 두 한도와 초기화 시각을 각각 읽음");
        Check(data!.PlanLabel is null && GeminiWeb.Parse(page + "\nAI Plus(으)로 사용량 늘리기\n업그레이드", now)?.PlanLabel == "Free" &&
            GeminiWeb.Parse(page + "\nAI Pro(으)로 사용량 늘리기\n업그레이드", now)?.PlanLabel is null, "Gemini 요금제는 AI Plus를 권할 때만 Free");
        Check(GeminiWeb.Plan(page + "\nPRO\nAI Ultra(으)로 사용량 늘리기") == "Pro" && GeminiWeb.Plan("ULTRA\n" + page) == "Ultra" && GeminiWeb.Plan(page + "\nPro") is null &&
            GeminiWeb.Plan("PRO\nULTRA\n" + page) is null, "유료 계정은 화면의 배지로 요금제를 읽고, 둘이면 추측하지 않음");
        Check(GeminiWeb.Parse("CANARY 40% 사용됨\n로그인", now) is null && GeminiWeb.Parse("현재 사용량\n10% 사용됨\n20% 사용됨\n주간 한도\n5% 사용됨", now) is { FiveHour: null, Weekly.Used: 5 }, "Gemini 화면이 다르면 숫자를 추측하지 않음");
        Check(GeminiWeb.ResetTime("오전 1:05에 초기화", now) == At(2026, 12, 24, 1, 5) && GeminiWeb.ResetTime("1월 2일 오전 12:00에 초기화", now) == At(2027, 1, 2, 0, 0), "Gemini 초기화 시각은 다음 날과 다음 해로 넘어감");

        Directory.CreateDirectory(root);
        string browser = Path.Combine(root, "msedge.exe"), profile = Path.Combine(root, "gemini-browser"), numbers = Path.Combine(root, "gemini-usage.json");
        File.WriteAllText(browser, "");
        int asked = 0;
        (string Text, bool SignedOut, string? Account) answer = (page, false, null);
        var web = new GeminiWeb(root) { Page = (_, _) => { asked++; return Task.FromResult(answer); } };
        using var source = new UsageSource(ServiceKind.Gemini) { GeminiUsage = web.ReadAsync };
        await source.TickAsync(true);
        Check(asked == 0 && source is { Failed: true, Status: "로그인 필요" }, "Gemini는 로그인하기 전에 브라우저를 켜지 않음");
        var (command, prepare) = web.LoginCommands([browser]).Single();
        Check(command.Window && command.FileName == browser && command.Arguments.Contains("--user-data-dir=" + profile), "Gemini 로그인은 앱 전용 폴더로 창을 엶");
        prepare();
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "Local State"), "{}");
        Check(web.LoginCommands([Path.Combine(root, "chrome.exe")]).Single().Command.FileName == browser, "로그인한 브라우저를 기억해 다른 브라우저로 열지 않음");
        await source.TickAsync(true);
        Check(asked == 1 && source is { Failed: false, Data: { FiveHour.Used: 12, Weekly.Used: 3.5 } } && (Next(source) - DateTimeOffset.UtcNow).TotalSeconds is > 50 and <= 60, "로그인 뒤 사용량을 읽고 1분 뒤 다시 조회");
        Check(new[] { (0, false), (4, true), (5, false), (90, false), (5, true) }.Select(x => GeminiWeb.Every(TimeSpan.FromMinutes(x.Item1), x.Item2).TotalMinutes).SequenceEqual([1d, 1, 1, 1, 5]), "Gemini는 1분, 자리를 비우면 5분");
        Check(!File.ReadAllText(numbers).Contains("CANARY"), "Gemini 화면 글은 파일에 남기지 않음");
        using (var other = new UsageSource(ServiceKind.Gemini) { GeminiUsage = web.ReadAsync })
        {
            await other.TickAsync();
            Check(asked == 1 && other.Data?.FiveHour?.Used == 12, "3D와 미니 모드는 저장된 숫자를 함께 씀");
        }
        string account = GeminiWeb.AccountHash("Canary@Example.com")!, later = GeminiWeb.AccountHash("other@example.com")!;
        answer = (page + "\nPRO", false, account);
        await web.ReadAsync(true, default);
        File.WriteAllText(numbers, File.ReadAllText(numbers).Replace("\"at\":", "\"at\":1,\"was\":")); // long ago: asked again
        var again = await web.ReadAsync(true, default);
        Check(again.Data.PlanLabel == "Pro" && web.PlanOf(account.ToUpperInvariant(), DateTimeOffset.UtcNow) == "Pro" && web.PlanOf(later, DateTimeOffset.UtcNow) is null &&
            !File.ReadAllText(numbers).Contains("canary", StringComparison.OrdinalIgnoreCase), "같은 계정의 Antigravity만 Gemini 화면의 요금제를 함께 쓰고, 주소는 남기지 않음");
        asked = 1;
        File.WriteAllText(Path.Combine(profile, "lockfile"), "");
        File.WriteAllText(numbers, "{\"at\":" + DateTimeOffset.UtcNow.AddMinutes(-15).ToUnixTimeMilliseconds() + ",\"windows\":[{\"kind\":\"5h\",\"used\":7,\"resetsAt\":null}]}");
        source.Reconnect();
        await source.TickAsync();
        Check(asked == 1 && source.Data?.FiveHour?.Used == 7 && Next(source) - DateTimeOffset.UtcNow < TimeSpan.FromSeconds(16) && !web.SignOut() && web.LoginCommands([browser]).Count == 0, "전용 브라우저가 열려 있으면 조회·로그인·삭제를 하지 않고 마지막 숫자 유지");
        File.Delete(Path.Combine(profile, "lockfile"));
        answer = ("CANARY", false, null);
        source.Reconnect();
        await source.TickAsync();
        Check(source is { Failed: true, Status: "화면을 읽지 못함" }, "Gemini 화면을 읽지 못한 것과 로그인 필요를 구분");
        answer = ("로그인", true, null);
        source.Reconnect();
        await source.TickAsync();
        Check(source is { Failed: true, Status: "로그인 필요", Data: null } && !File.Exists(numbers), "로그인이 풀리면 이전 숫자를 지움");
        Check(web.SignOut() && !Directory.Exists(profile) && !File.Exists(Path.Combine(root, "gemini-browser.txt")), "로그아웃하면 저장한 로그인 폴더를 지움");
        Check(new MonitorSettings() is { GeminiWebEnabled: false }, "Gemini는 처음에 꺼져 있음");
    }

    /// <summary>Every status and label the code stores in Korean (Usage.cs, UsageCli.cs, GeminiWeb.cs, ClaudeAccounts.cs).</summary>
    private static readonly string[] Statuses =
    [
        "연결 중", "비활성", "브라우저 로그인 대기 중", "로그인·사용량 확인 중", "연결 확인됨 · 방금 갱신", "자동 갱신", "데이터 확인 필요", "연결 실패 · 자동 재시도",
        "CLI 설치 필요", "CLI 업데이트 필요", "조회 실패 · 자동 재시도", "CLI 실행 실패 · 자동 재시도", "CLI 응답 없음 · 자동 재시도", "로그인 필요",
        "요금제 정보 없음", "한도 정보 없음", "확인 중", "화면을 읽지 못함", "브라우저를 열지 못함"
    ];

    private static bool Hangul(string text) => text.Any(letter => letter is >= '가' and <= '힣' or >= 'ㄱ' and <= 'ㅣ');

    private static IEnumerable<Control> Inside(Control control) => control.Controls.Cast<Control>().SelectMany(child => Inside(child).Prepend(child));

    private static IEnumerable<string> MenuTexts(ToolStripItemCollection items) =>
        items.OfType<ToolStripMenuItem>().SelectMany(item => MenuTexts(item.DropDownItems).Prepend(item.Text!));

    /// <summary>The language file (a made-up one), the shown texts, and that English fits. Nothing is shown on screen.</summary>
    private static void CheckLanguage(string directory)
    {
        var windows = CultureInfo.CurrentUICulture;
        try
        {
            Check(!Lang.English && Lang.Follow is null, "검사는 한국어로 돌고 언어 파일을 따르지 않음");
            string file = Path.Combine(directory, "AgentMonitoring", "language.txt");
            Check(Lang.Save(true, file) && File.ReadAllBytes(file).SequenceEqual("en"u8.ToArray()) && Lang.Save(false, file) && File.ReadAllText(file) == "ko",
                "언어 저장: 폴더를 만들고 BOM 없이 en·ko");
            Check(!Lang.Save(true, Path.Combine(file, "below a file", "language.txt")), "언어를 저장할 수 없으면 false");
            bool Loaded(string? content, string culture)
            {
                if (content is null) File.Delete(file); else File.WriteAllText(file, content);
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                Lang.Load(file);
                return Lang.English;
            }
            Check(Loaded("en", "ko-KR") && !Loaded(" ko\r\n", "en-US") && Loaded("en\n", "ko-KR"), "파일의 언어가 Windows 언어보다 먼저");
            Check(!Loaded(null, "ko-KR") && Loaded(null, "de-DE") && !Loaded("english", "ko-KR") && Loaded("", "en-US"), "파일이 없거나 다른 값이면 Windows 표시 언어");

            Lang.English = false;
            Check(Lang.T("가", "a") == "가" && Statuses.All(status => Lang.Show(status) == status), "한국어에서는 글 그대로");
            var soon = DateTimeOffset.UtcNow;
            Check(MonitorForm.Countdown(soon.AddMinutes(134.5)) == "2시간 14분 후", "한국어 남은 시간");
            Lang.English = true;
            var stored = Statuses.Concat(["팀", "개인", "5시간", "주간", "월간", "Gemini 5시간", "Gemini 주간", "Claude·GPT 5시간", "Claude·GPT 주간", "Claude · 팀", "Claude · Synth Org (개인)", "자동 갱신 · 요금제 정보 없음"])
                .Concat(Statuses.Select(status => "로그인 절차 완료 · " + status)).ToArray();
            Check(Lang.T("가", "a") == "a" && stored.All(text => !Hangul(Lang.Show(text))), "영어에서는 저장된 모든 상태·라벨에 한글이 남지 않음");
            Check(Lang.Show("Claude · 팀") == "Claude · Team" && Lang.Show("Synth Org (개인)") == "Synth Org (Personal)" &&
                Lang.Show("연결 확인됨 · 방금 갱신") == "Connected · updated just now" && Lang.Show("개발팀") == "개발팀" && Lang.Show("Claude·GPT") == "Claude·GPT", "조합된 글은 부분마다, 모르는 글은 그대로");
            Check(MonitorForm.Countdown(soon.AddMinutes(134.5)) == "in 2h 14m" && MonitorForm.Countdown(soon.AddHours(51.5)) == "in 2d 3h" &&
                MonitorForm.Countdown(soon.AddMinutes(4.5)) == "in 5m" && MonitorForm.Countdown(soon.AddSeconds(-1)) == "checking reset" &&
                MonitorForm.ShortCountdown(soon.AddSeconds(-1)) == "checking", "영어 남은 시간");
            var copied = new[] { ServiceKind.Claude, ServiceKind.Codex, ServiceKind.Antigravity }
                .SelectMany(kind => new[] { ConnectionForm.CliText(kind, false), ConnectionForm.CliText(kind, true) }).ToArray();
            Check(copied.All(text => !Hangul(text)) && copied[0].Contains("irm https://claude.ai/install.ps1 | iex") && copied[5].Contains("agy update"), "복사하는 설치·업데이트 글도 영어");

            // Switching: made in Korean, then asked for English.
            Lang.English = false;
            var cli = new SyntheticCli();
            using var codex = new UsageSource(false, cli);
            using var claude = new UsageSource(true, cli, Path.Combine(directory, "claude"));
            using var antigravity = new UsageSource(ServiceKind.Antigravity, cli);
            using var gemini = new UsageSource(ServiceKind.Gemini, cli);
            claude.SetAccountLabel("팀");
            using var monitor = new MonitorForm(codex, claude, false, new MonitorSettings(), antigravity, gemini: gemini);
            Lang.Follow = file;
            monitor.SetLanguage(true);
            Check(Lang.English && File.ReadAllText(file) == "en" && monitor.Text == "AI Usage Monitor" && !Hangul(monitor.AccessibleName!), "언어를 바꾸면 저장하고 제목도 바뀜");
            var characters = (ContextMenuStrip)typeof(MonitorForm).GetField("characterMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(monitor)!;
            Check(MenuTexts(characters.Items).All(text => !Hangul(text)) && MenuTexts(characters.Items).Contains("Follow mouse"), "캐릭터 메뉴도 바뀜");
            using (var tray = monitor.BuildTrayMenu())
            {
                var texts = MenuTexts(tray.Items).ToArray();
                Check(texts.Where(Hangul).SequenceEqual(new[] { "언어 / Language", "한국어" }) && texts.Contains("Enable Claude · Team") && texts.Contains("Quit"),
                    "영어 트레이 메뉴의 한글은 '언어 / Language'와 '한국어'뿐");
                var language = tray.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "언어 / Language").DropDownItems.OfType<ToolStripMenuItem>().ToArray();
                Check(language is [{ Text: "한국어", Checked: false }, { Text: "English", Checked: true }], "현재 언어에 체크");
            }

            // The information window: no Korean but the switch, and everything inside its column.
            int Width(Control control) => TextRenderer.MeasureText(control.Text, control.Font).Width;
            using (var dialog = new ConnectionForm(new[] { codex, claude, antigravity, gemini }, (_, _) => { }))
            {
                dialog.SetReleaseNotice(new UpdateNotice(new Version(1, 0, 0), "", new Uri("https://example.invalid/"), false));
                var controls = Inside(dialog).ToArray();
                Check(dialog.Text == "Info" && controls.Where(control => Hangul(control.Text) || Hangul(control.AccessibleName ?? "")).Select(control => control.Text).SequenceEqual(new[] { "한국어" }),
                    "영어 정보 창의 한글은 '한국어'뿐");
                var switches = controls.OfType<Button>().Where(button => button.Text is "한국어" or "English").ToArray();
                Check(switches.Length == 2 && switches.All(button => button.Enabled) && switches.Sum(button => button.PreferredSize.Width) <= 214, "정보 창 위에 두 언어 버튼");
                Check(new[] { "Sign in", "Sign out", "Copy install text", "Copy update text", "Cancel sign-in" }.All(text => TextRenderer.MeasureText(text, dialog.Font).Width <= 150) &&
                    controls.OfType<CheckBox>().All(box => box.PreferredSize.Width <= 160), "영어 버튼과 서비스 이름이 열 너비 안");
                var intro = controls.OfType<Label>().Single(label => label.Text.StartsWith("Click a service"));
                Check(Width(intro) <= 420, "영어 안내 두 줄이 버튼 옆 너비 안");
            }
            using (var bitmap = new Bitmap(1, 1))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var value = new Font("맑은 고딕", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var hint = new Font("맑은 고딕", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var tooWide = Statuses.Select(Lang.Show).Where(text => graphics.MeasureString(text, value).Width > 202)
                    .Concat(new[] { "Turn on in Info (!)", "Copy the text in Info (!)", "Sign in from Info (!)" }.Where(text => graphics.MeasureString(text, hint).Width > 202)).ToArray();
                Check(tooWide.Length == 0, "바에 그리는 영어 글이 칸(202px) 안: " + string.Join(", ", tooWide));
            }
            using (var intro = new Office3dIntroForm(new Office3dInstaller(), () => { }, () => { }))
            {
                bool Fits() => intro.Controls.OfType<Label>().All(label => TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, int.MaxValue), TextFormatFlags.WordBreak).Height <= label.Height) &&
                    intro.Controls.OfType<Button>().All(button => Width(button) <= button.Width - 8);
                Check(intro.Controls.OfType<Control>().All(control => !Hangul(control.Text)) && !Hangul(intro.Text) && Fits(), "영어 3D 소개 창이 칸 안");
                Lang.English = false;
                intro.Retranslate();
                Check(intro.Text == "3D 사무실 소개" && intro.Controls.OfType<Button>().Any(button => button.Text == "3D 설치") && Fits(), "열린 3D 소개 창도 다시 한국어로");
            }
            Lang.English = true; // as the bar was made
            monitor.SetLanguage(false);
            Check(File.ReadAllText(file) == "ko" && monitor.Text == "AI 사용량 모니터" && MenuTexts(characters.Items).Contains("마우스 따라가기"), "다시 한국어로 바꾸고 저장");
        }
        finally
        {
            Lang.English = false;
            Lang.Follow = null;
            CultureInfo.CurrentUICulture = windows;
        }
    }

    /// <summary>The makers' logo files are not built in; our own drawn marks are.</summary>
    private static void CheckNoLogos()
    {
        var names = typeof(MonitorForm).Assembly.GetManifestResourceNames();
        Check(!new[] { "GptLogo.png", "ClaudeLogo.png", "AntigravityLogo.png", "GeminiLogo.png" }.Any(names.Contains), "타사 로고 그림 파일은 앱에 들어 있지 않음");
        foreach (var kind in Enum.GetValues<ServiceKind>())
        {
            using var sheet = ServiceMarks.Sheet(kind);
            Check(sheet.Size == new Size(54 * 16, 54 * 10), kind + " 그림: 54px 칸 16개씩 151장");
        }
    }

    private static void CheckMarks()
    {
        var clock = new ServiceMarks.Clock();
        Check(clock.Advance(10, ServiceKind.Claude) == 90 && clock.Advance(10.4, ServiceKind.Claude) == 100 &&
            clock.Advance(16, ServiceKind.Claude) == 90, "시작 자세부터 초당 25장, 6초마다 반복");
        Check(clock.Stop() == 150 && clock.Advance(20, ServiceKind.Claude) == 90, "멈추면 쉬는 모습, 다시 켜면 시작 자세부터");
        Check(ServiceMarks.Home(ServiceKind.Codex) == 73 && ServiceMarks.Home(ServiceKind.Gemini) == 0 && ServiceMarks.Home(ServiceKind.Antigravity) == 0, "서비스별 시작 자세");
        var still = new ServiceMarks.Pose(1, 0, 0, 1, 0, 0, 0, 1);
        foreach (var kind in Enum.GetValues<ServiceKind>())
            Check(ServiceMarks.Letter(kind, 0, 150) == still && Enumerable.Range(0, 150).Any(frame => ServiceMarks.Letter(kind, 0, frame) != still),
                kind + " 이름 글자: 쉴 때는 제자리, 움직일 때는 식대로");
        Check(Enumerable.Range(0, 150).All(frame => ServiceMarks.Letter(ServiceKind.Gemini, 0, frame).Y is <= 0 and >= -22.01f) &&
            ServiceMarks.Letter(ServiceKind.Codex, 0, 11).Opacity < .7f && ServiceMarks.Letter(ServiceKind.Codex, 1, 0).Opacity == 1, "Gemini 뛰기 높이, Codex 첫 장은 첫 글자");

        using var codex = new UsageSource(false, new SyntheticCli());
        using var claude = new UsageSource(true, new SyntheticCli(), Path.Combine(Path.GetTempPath(), "usage-marks-none"));
        var settings = new MonitorSettings();
        using var monitor = new MonitorForm(codex, claude, false, settings);
        monitor.PreviewOrange(0, 1);
        Check(monitor.AnimateMarks() == 2 && monitor.AnimateMarks() == 0, "일이 없어도 모두 움직이고, 한 장에 한 번만 다시 그림");
        monitor.PreviewOrange(0, 2);
        Check(monitor.AnimateMarks() == 2 && monitor.AnimateMarks() == 0, "다음 장에서 다시 움직임");
        settings.VisualEffects = false;
        Check(monitor.AnimateMarks() == 2 && monitor.AnimateMarks() == 0, "애니메이션을 끄면 쉬는 모습으로 멈춤");
    }

    private static void CheckTexts()
    {
        var now = new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero); // noon in Seoul
        DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);
        var all = UsageText.Claude("You are using your subscription\r\nCurrent session: 3% used · 19m of 5h · resets Dec 23, 3:30pm (Asia/Seoul)\r\n" +
            "Current week (all models): 23% used · day 1 of 7 · resets Dec 29, 3pm (Asia/Seoul)\r\nCurrent week (Fable): 9.5% used · resets Dec 29, 3pm (Asia/Seoul)", now, "Max 5x");
        Check(all is { FiveHour.Used: 3, Weekly.Used: 23, PlanLabel: "Max 5x", ScopedWeekly: [{ Label: "Fable", Quota.Used: 9.5 }] } &&
            all.FiveHour.Reset == Utc(2026, 12, 23, 6, 30) && all.Weekly.Reset == Utc(2026, 12, 29, 6), "/usage 글에서 5시간·주간·모델별 사용률과 초기화 시각");
        Check(UsageText.Claude("Not signed in", now) is { FiveHour: null, Weekly: null, ScopedWeekly.Count: 0 }, "모르는 글은 수치 없음");
        Check(UsageText.Reset("resets 3am (Asia/Seoul)", now) == Utc(2026, 12, 23, 18) && UsageText.Reset("resets 12pm (Asia/Seoul)", now) == now,
            "날짜 없는 시각은 다음에 오는 시각");
        Check(UsageText.Reset("resets Jan 2, 12am (Asia/Seoul)", now) == Utc(2027, 1, 1, 15) && UsageText.Reset("resets Jan 5, 2027, 3pm (UTC)", now) == Utc(2027, 1, 5, 15),
            "해가 바뀌는 초기화 날짜");
        Check(UsageText.Reset("resets Dec 23, 3pm (America/Los_Angeles)", now) == Utc(2026, 12, 23, 23), "PC와 다른 시간대");
        Check(new[] { "resets Foo 3, 3pm (UTC)", "resets Feb 31, 3pm (UTC)", "resets 3pm (Nowhere/None)", "resets soon", "" }.All(text => UsageText.Reset(text, now) is null), "잘못된 시각은 비워 둠");
    }

    private static void CheckSchedule()
    {
        var now = DateTimeOffset.UtcNow;
        bool Due(bool healthy, bool active, int quiet, int last, int next) => UsageSource.RequestDue(healthy, active, TimeSpan.FromSeconds(quiet), now, now.AddSeconds(next), now.AddSeconds(-last));
        Check(Due(true, true, 6, 31, 80) && !Due(true, true, 6, 20, 100) && !Due(true, true, 1, 40, 80), "답변이 끝나 조용해지면 앞 조회 30초 뒤부터 바로 조회");
        Check(Due(true, true, 1, 61, 60) && !Due(true, false, 100, 61, 60) && Due(true, false, 100, 121, -1), "작업 중 60초, 쉬는 중 2분");
        Check(!Due(false, true, 6, 100, 200), "실패한 뒤에는 활동이 있어도 정한 시간만큼 대기");
        Check(UsageSource.Rest(false).TotalMinutes == 2 && UsageSource.Rest(true).TotalMinutes == 5, "쉬는 중 2분, 자리를 비우면 5분");
    }

    /// <summary>Codex numbers from its session file, and no questions while the screen is locked. Made-up folder and numbers.</summary>
    private static async Task CheckLightAsync(string directory)
    {
        string sessions = Path.Combine(directory, "sessions"), file = Path.Combine(sessions, "rollout-test.jsonl");
        Directory.CreateDirectory(sessions);
        string Line(double used, DateTimeOffset at, string plan = "pro", string id = "codex", int minutes = 300) => JsonSerializer.Serialize(new { timestamp = at.ToString("O"), type = "event_msg",
            payload = new { type = "token_count", rate_limits = new { limit_id = id, plan_type = plan, primary = new { used_percent = used, window_minutes = minutes, resets_at = at.AddHours(1).ToUnixTimeSeconds() }, secondary = (object?)null } } });
        var soon = DateTimeOffset.UtcNow.AddSeconds(20);
        Check(UsageParser.CodexLog(Line(5, soon) + "\n" + Line(8, soon) + "\n" + Line(9, soon, id: "other") + "\n{\"rate_limits\" half") is { FiveHour.Used: 8, PlanLabel: "Pro" } && UsageParser.CodexLog("{}\n") is null,
            "Codex 기록의 마지막 한도만 읽고 다른 한도·깨진 줄은 무시");
        int asked = 0;
        var cli = new SyntheticCli { Codex = () => { asked++; return "{\"accountId\":\"a\",\"rateLimits\":{\"planType\":\"pro\",\"primary\":{\"usedPercent\":10,\"windowDurationMins\":300},\"secondary\":null}}"; } };
        string? before = Environment.GetEnvironmentVariable("CODEX_HOME");
        Environment.SetEnvironmentVariable("CODEX_HOME", directory);
        using var source = new UsageSource(ServiceKind.Codex, cli);
        Environment.SetEnvironmentVariable("CODEX_HOME", before);
        await source.TickAsync(true);
        async Task Written(string line)
        {
            await File.AppendAllTextAsync(file, line + "\n");
            typeof(UsageSource).GetField("fileReadAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(source, 0L);
            for (int i = 0; i < 20; i++) { await Task.Delay(20); await source.TickAsync(); }
        }
        await Written(Line(37, soon));
        Check(source.Data?.FiveHour?.Used == 37 && asked == 1, "Codex 답변 뒤 숫자는 기록 파일에서 읽고 CLI를 켜지 않음");
        await Written(Line(90, soon.AddSeconds(5), plan: "free"));
        await Written(Line(90, soon.AddSeconds(6), minutes: 10080));
        Check(source.Data?.FiveHour?.Used == 37 && asked == 1, "다른 요금제나 빠진 한도의 기록은 무시");

        var next = typeof(UsageSource).GetField("nextRequest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        source.SetAway(true);
        next.SetValue(source, DateTimeOffset.UtcNow.AddMinutes(-1));
        await source.TickAsync();
        Check(asked == 1, "화면이 잠긴 동안에는 조회하지 않음");
        next.SetValue(source, DateTimeOffset.UtcNow.AddMinutes(3));
        typeof(UsageSource).GetProperty("Data")!.SetValue(source, source.Data! with { Retrieved = DateTimeOffset.UtcNow.AddMinutes(-5) });
        source.SetAway(false);
        await source.TickAsync();
        Check(asked == 2, "잠금을 풀면 바로 다시 조회");
        source.Look();
        await source.TickAsync();
        Check(asked == 2, "방금 읽은 숫자는 창을 봐도 다시 묻지 않음");
    }

    private static DateTimeOffset Next(UsageSource source) => (DateTimeOffset)typeof(UsageSource)
        .GetField("nextRequest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(source)!;

    private static async Task CheckSourceAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        string config = Path.Combine(directory, ".claude.json");
        WriteGlobalConfig(config, "Org", null, "account-1", "org-1");
        var cli = new SyntheticCli { Status = _ => "{\"loggedIn\":true,\"subscriptionType\":\"max\",\"planTier\":\"max_20x\",\"email\":\"synthetic.user@example.invalid\"}" };
        using var source = new UsageSource(true, cli, directory);
        await source.TickAsync(true);
        await source.TickAsync(true);
        Check(source is { Failed: false, Data: { FiveHour.Remaining: 71, PlanLabel: "Max 20x" } } && cli.StatusCalls == 1, "사용량과 요금제, 요금제는 계정마다 한 번만 조회");
        cli.Usage = (_, _) => throw new UsageCliException("조회 실패 · 자동 재시도");
        var waits = new List<double>();
        for (int i = 0; i < 6; i++) { await source.TickAsync(true); waits.Add(Math.Round((Next(source) - DateTimeOffset.UtcNow).TotalSeconds / 10) * 10); }
        Check(source.Failed && source.Data?.FiveHour?.Remaining == 71 && waits.SequenceEqual(new double[] { 60, 120, 240, 480, 600, 600 }), "일시 오류는 마지막 수치를 유지하고 점점 길게 대기");
        // Another account in the folder: the earlier numbers and plan never stand under it.
        WriteGlobalConfig(config, "Org", null, "account-2", "org-2");
        await source.TickAsync(true);
        Check(source.Data is null, "계정이 바뀌면 이전 계정의 수치 제거");
        cli.Usage = (_, _) => Task.FromResult(SyntheticCli.Usage29);
        cli.Status = _ => "{\"loggedIn\":true,\"subscriptionType\":\"pro\"}";
        await source.TickAsync(true);
        Check(source.Data?.PlanLabel == "Pro", "바뀐 계정의 요금제를 다시 조회");
        cli.Usage = (_, _) => Task.FromResult("Please run /login");
        cli.Status = _ => "{\"loggedIn\":false}";
        await source.TickAsync(true);
        Check(source is { Failed: true, Data: null, Status: "로그인 필요", NeedsCli: false }, "로그아웃이면 로그인 필요");
        cli.Status = _ => "{\"loggedIn\":true}";
        await source.TickAsync(true);
        Check(source.Status == "한도 정보 없음", "로그인돼 있는데 모르는 글이면 로그인 필요로 오인하지 않음");
        // Signed in again in a terminal while waiting after failures.
        File.WriteAllText(Path.Combine(directory, ".credentials.json"), "{}");
        int asked = cli.Calls;
        typeof(UsageSource).GetField("lastRequest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(source, DateTimeOffset.UtcNow.AddSeconds(-16));
        cli.Usage = (_, _) => Task.FromResult(SyntheticCli.Usage29);
        SpinWait.SpinUntil(() => source.HasActivity, 3000);
        await Task.Delay(100);
        await source.TickAsync();
        Check(cli.Calls == asked + 1 && !source.Failed, "실패 대기 중이라도 새로 로그인하면 바로 조회");
        // First installation: the transcript folder appears later.
        string projects = Path.Combine(directory, "projects");
        Directory.CreateDirectory(projects);
        await source.TickAsync(true);
        File.WriteAllText(Path.Combine(projects, "a.jsonl"), "{}");
        Check(SpinWait.SpinUntil(() => source.HasActivity, 3000), "나중에 생긴 대화 폴더도 감지");
        cli.Codex = () => """{"accountId":"a","rateLimits":{"planType":"prolite","primary":{"usedPercent":4,"windowDurationMins":10080}}}""";
        using var codex = new UsageSource(false, cli);
        await codex.TickAsync(true);
        Check(codex.Data is { PlanLabel: "Pro Lite", Weekly.Remaining: 96 }, "Codex 사용량");
        cli.Codex = () => """{"accountId":"a","rateLimits":{"planType":"free","primary":{"usedPercent":0,"windowDurationMins":1440}}}""";
        await codex.TickAsync(true);
        Check(codex is { Failed: true, Data: null, Status: "한도 정보 없음" }, "Codex가 모르는 기간만 답하면 이전 수치 제거");
        await CheckAntigravityAsync(Path.Combine(directory, "settings.json"));
    }

    private const string AntigravityGroups = """{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.25,"reset_time":"2027-01-02T00:00:00Z"},{"id":"gemini-5h","window":"5h","remaining_fraction":0.9,"reset_time":"2026-12-31T00:00:00Z"}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","remaining_fraction":0,"reset_time":"0001-01-01T00:00:00Z"},{"id":"3p-5h","disabled":true,"remaining_fraction":1}]},{"name":"New","buckets":[{"remaining_fraction":0}]}]}}}""";

    private static async Task CheckAntigravityAsync(string settingsFile)
    {
        Snapshot Parse(string json) { using var document = JsonDocument.Parse(json); return UsageParser.Antigravity(document.RootElement, DateTimeOffset.UtcNow); }
        Check(Parse(AntigravityGroups) is { FiveHour: null, Weekly: null, ModelLimits: [{ Title: "Gemini 5시간", Quota: { Used: 10, Reset: { Year: 2026, Day: 31 } } },
            { Title: "Gemini 주간", Quota: { Used: 75, Reset: { Year: 2027, Day: 2 } } }, { Title: "Claude·GPT 주간", Quota: { Used: 100, Reset: null } }] },
            "Antigravity 한도를 따로 읽고, 꺼진 한도와 모르는 묶음은 뺌");
        // The shape agy 1.6.4 answers with.
        string soon = DateTimeOffset.UtcNow.AddMinutes(134.5).ToString("O"), later = DateTimeOffset.UtcNow.AddHours(51.5).ToString("O");
        var four = Parse($$"""{"command":{"data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.4,"reset_time":"{{later}}"},{"id":"gemini-5h","window":"5h","remaining_fraction":0.875,"reset_time":"{{soon}}"}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0,"reset_time":"{{later}}"},{"id":"3p-5h","window":"5h","remaining_fraction":1}]}]} } }""");
        Check(four.ModelLimits.Select(limit => (limit.Title, limit.Quota.Remaining)).SequenceEqual(new[] { ("Gemini 5시간", 87.5), ("Gemini 주간", 40d), ("Claude·GPT 5시간", 100d), ("Claude·GPT 주간", 0d) }) &&
            four.ModelLimits[2].Quota.Reset is null, "Antigravity 한도 네 개를 모두 읽음");
        Check(MonitorForm.LimitDetails(four) == "Gemini 5시간 · 87.5% 남음 · 2시간 14분 후 초기화\nGemini 주간 · 40% 남음 · 2일 3시간 후 초기화\nClaude·GPT 5시간 · 100% 남음\nClaude·GPT 주간 · 0% 남음 · 2일 3시간 후 초기화",
            "마우스 안내에 한도 이름, 남은 비율, 초기화까지 남은 시간");
        Lang.English = true;
        try
        {
            Check(MonitorForm.LimitDetails(four) == "Gemini 5 hours · 87.5% left · resets in 2h 14m\nGemini weekly · 40% left · resets in 2d 3h\nClaude·GPT 5 hours · 100% left\nClaude·GPT weekly · 0% left · resets in 2d 3h", "영어 마우스 안내");
        }
        finally { Lang.English = false; }
        Check(Parse("""{"groups":[{"name":"Gemini","buckets":[{"id":"gemini-monthly","window":"monthly","remaining_fraction":0.1},{"id":"gemini-5h","window":"5h","remaining_fraction":0.5}]}]}""") is { ModelLimits: [{ Title: "Gemini 5시간" }] } &&
            MonitorForm.LimitDetails(null) == "", "모르는 기간의 한도는 다른 한도로 표시하지 않음");
        Check(Parse("""{"groups":[{"name":"Gemini","buckets":[{"id":"gemini-weekly","remaining_fraction":0.6}]}]}""") is { ModelLimits: [{ Title: "Gemini 주간", Quota.Used: 40 }] }, "한도가 하나면 하나만");
        Check(new[] { "{}", "[]", """{"groups":[{"name":"Gemini","buckets":[{"remaining_fraction":2},{"remaining_fraction":"1"},7]}]}""" }.All(json => Parse(json).ModelLimits.Count == 0), "모르는 답은 수치 없음");
        var cli = new SyntheticCli { Antigravity = () => ("a", AntigravityGroups) };
        using var source = new UsageSource(ServiceKind.Antigravity, cli);
        await source.TickAsync(true);
        Check(source is { Failed: false, Name: "Antigravity", Data.ModelLimits: [_, { Quota.Remaining: 25 }, _] } && Math.Abs((Next(source) - DateTimeOffset.UtcNow).TotalSeconds - 120) < 5, "Antigravity 사용량, 다음 조회는 2분 뒤");
        cli.Antigravity = () => throw new UsageCliException("조회 실패 · 자동 재시도");
        await source.TickAsync(true);
        Check(source is { Failed: true, Data.ModelLimits: [_, { Quota.Remaining: 25 }, _] }, "Antigravity 일시 오류는 마지막 수치 유지");
        cli.Antigravity = () => ("b", "{}");
        await source.TickAsync(true);
        Check(source is { Data: null, Status: "한도 정보 없음" }, "Antigravity 계정이 바뀌면 이전 수치 제거");
        cli.Antigravity = () => throw new UsageCliException("로그인 필요", login: true);
        await source.TickAsync(true);
        Check(source is { Data: null, Status: "로그인 필요", NeedsCli: false }, "Antigravity 로그아웃이면 로그인 필요");
        File.WriteAllText(settingsFile, """{"CodexEnabled":false,"GeminiEnabled":true}""");
        var settings = MonitorSettings.Load(settingsFile);
        Check(settings is { CodexEnabled: false, ClaudeEnabled: true, AntigravityEnabled: false, GeminiWebEnabled: false }, "이전 Gemini 설정이 남은 파일도 그대로 읽고 Antigravity와 Gemini는 꺼진 채 시작");
        settings.SetEnabled(ServiceKind.Antigravity, true);
        settings.Save(settingsFile);
        Check(MonitorSettings.Load(settingsFile).IsEnabled(ServiceKind.Antigravity) && !File.ReadAllText(settingsFile).Contains("\"GeminiEnabled\""), "Antigravity 켜짐 저장");
        MonitorSettings.FollowOffice(["--from-3d", "--services=claude,gemini"], settingsFile);
        var followed = MonitorSettings.Load(settingsFile);
        Check(followed.ClaudeEnabled && followed.GeminiWebEnabled && !followed.CodexEnabled && !followed.AntigravityEnabled, "3D에서 켠 서비스 따르기");
        MonitorSettings.FollowOffice(["--from-3d"], settingsFile);
        Check(!MonitorSettings.Load(settingsFile).CodexEnabled, "목록이 없으면 설정 유지");
        MonitorSettings.FollowOffice(["--from-3d", "--services=claude,codex,antigravity,gemini"], settingsFile);
        Check(MonitorSettings.Load(settingsFile).AntigravityEnabled, "3D의 Antigravity 켜짐 따르기");
        Check(ConnectionForm.CliText(ServiceKind.Antigravity, false).Contains("irm https://antigravity.google/cli/install.ps1 | iex") && ConnectionForm.CliText(ServiceKind.Antigravity, true).Contains("agy update"), "Antigravity 설치·업데이트 글");
    }

    private static async Task CheckProgramsAsync(string root)
    {
        Directory.CreateDirectory(root);
        string shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        string script = Path.Combine(root, "cli.ps1"), log = script + ".calls";
        OfficialLogin.LoginCommand Fake(bool claude) => new(shell, new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(claude ? ["auth", "login"] : new[] { "login" }).ToArray());
        UsageCli Make(string body, double seconds = 20)
        {
            File.Delete(log);
            File.WriteAllText(script, "Add-Content -LiteralPath '" + log + "' -Value (($args -join ' ') + '|' + $env:CLAUDE_CONFIG_DIR + '|' + $env:ANTHROPIC_API_KEY + $env:CLAUDE_CODE_OAUTH_TOKEN + '|' + $env:CLAUDE_CODE_GIT_BASH_PATH)\n" + body);
            return new UsageCli(Fake, TimeSpan.FromSeconds(seconds), root, () => Fake(false));
        }
        string[] Calls() => File.Exists(log) ? File.ReadAllLines(log) : [];
        async Task<UsageCliException?> Error(Func<Task> action) { try { await action(); return null; } catch (UsageCliException error) { return error; } }
        string other = Path.Combine(root, ".claude-other"), standard = Path.Combine(root, ".claude");
        const string good = "if ($args[0] -eq '--version') { '2.1.317 (Claude Code)'; exit 0 }\n[Console]::Error.Write('y' * 100000)\n'{\"result\":\"Current session: 7% used\",\"num_turns\":0}'";
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "synthetic-key");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN", "synthetic-token");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH", "bash-here");
        try
        {
            var cli = Make(good);
            string text = await cli.ClaudeUsageAsync(other, default);
            await cli.ClaudeUsageAsync(standard, default);
            var calls = Calls();
            Check(text == "Current session: 7% used" && calls.Length == 3 && calls[0].StartsWith("--version|") && calls[1].StartsWith("-p /usage ") && calls[1].Contains(UsageCli.UsageSession),
                "버전은 한 번만 확인하고 /usage만 실행");
            Check(calls[1].EndsWith("|" + other + "||bash-here") && calls[2].EndsWith("|||bash-here"), "계정 폴더로 실행하고 API 키 변수는 넘기지 않음, 기본 폴더는 변수 없이 실행");
        }
        finally { foreach (string name in new[] { "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_GIT_BASH_PATH" }) Environment.SetEnvironmentVariable(name, null); }
        var old = await Error(() => Make("'2.1.316 (Claude Code)'").ClaudeUsageAsync(other, default));
        Check(old is { Setup: true, Message: "CLI 업데이트 필요" } && Calls().Length == 1, "오래된 CLI에는 버전만 물어봄");
        var missing = new UsageCli(_ => null);
        Check(await Error(() => missing.ClaudeUsageAsync(other, default)) is { Setup: true, Message: "CLI 설치 필요" } && await Error(() => missing.CodexLimitsAsync(other, default)) is { Setup: true }, "CLI가 없으면 설치 필요");
        const string talk = "while ($line = [Console]::In.ReadLine()) { $id = ($line | ConvertFrom-Json).id; if ($id -eq 1) { 'noise'; '{\"id\":1,\"result\":{}}' } elseif ($id -eq 2) { ANSWER } }\nAdd-Content -LiteralPath '";
        var codex = Make(talk.Replace("ANSWER", "'{\"id\":2,\"result\":{\"accountId\":\"a\"}}'") + log + "' -Value 'left'");
        Check(await codex.CodexLimitsAsync(other, default) == "{\"accountId\":\"a\"}" && Calls().Last() == "left", "Codex app-server와 대화하고 스스로 끝나기를 기다림");
        codex = Make(talk.Replace("ANSWER", "'{\"id\":2,\"error\":{\"message\":\"authentication required for synthetic-secret\"}}'") + log + "' -Value 'left'");
        Check(await Error(() => codex.CodexLimitsAsync(other, default)) is { Login: true, Message: "로그인 필요" }, "Codex 로그아웃 구분, CLI 문구는 표시하지 않음");
        codex = Make(talk.Replace("ANSWER", "'{\"id\":2,\"error\":{\"message\":\"unknown variant account/rateLimits/read, expected one of account/login/start\"}}'") + log + "' -Value 'left'");
        Check(await Error(() => codex.CodexLimitsAsync(other, default)) is { Old: true, Message: "CLI 업데이트 필요" }, "오래된 Codex를 로그인 필요로 오인하지 않음");
        codex = Make(talk.Replace("ANSWER", "'{\"id\":2,\"error\":{\"message\":\"request to auth.openai.com failed\"}}'") + log + "' -Value 'left'");
        Check(await Error(() => codex.CodexLimitsAsync(other, default)) is { Login: false }, "로그인 서버 이름이 든 통신 오류를 로그아웃으로 오인하지 않음");
        const string agy = "$all = $args -join ' '\nif ($all -eq '--version') { '1.5.22'; exit 0 }\nif ($all -eq 'login --status') { 'Signed in as CASE.'; exit CODE }\n\"{`\"key`\":`\"$env:GEMINI_API_KEY$env:GOOGLE_API_KEY$env:AGY_ADC_AUTH$env:AGY_CLI_DISABLE_AUTO_UPDATE`\"}\"";
        foreach (string name in new[] { "GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH" }) Environment.SetEnvironmentVariable(name, "synthetic");
        try
        {
            var google = Make(agy.Replace("CASE", "x@example.invalid").Replace("CODE", "0"));
            var first = await google.AntigravityUsageAsync(default);
            await google.AntigravityUsageAsync(default);
            Check(first.Usage.Trim() == "{\"key\":\"true\"}" && first.Account.Length == 64 && !first.Account.Contains('@') &&
                Calls().Select(call => call.Split('|')[0]).SequenceEqual(new[] { "--version", "login --status", "usage --json", "login --status", "usage --json" }),
                "Antigravity는 로그인 확인 뒤 사용량만 묻고, API 키는 넘기지 않으며, 계정 주소는 남기지 않음");
            google = Make(agy.Replace("CASE", "nobody").Replace("CODE", "1"));
            Check(await Error(() => google.AntigravityUsageAsync(default)) is { Login: true, Setup: false, Message: "로그인 필요" } && !Calls().Any(call => call.StartsWith("usage")), "Antigravity 로그아웃이면 사용량을 묻지 않음");
        }
        finally { foreach (string name in new[] { "GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH" }) Environment.SetEnvironmentVariable(name, null); }
        Check(await Error(() => Make("'1.5.21'").AntigravityUsageAsync(default)) is { Old: true } && Calls().Length == 1 &&
            await Error(() => new UsageCli(findAntigravity: () => null).AntigravityUsageAsync(default)) is { Setup: true, Message: "CLI 설치 필요" }, "Antigravity CLI가 오래됐거나 없으면 안내");
        string local = Path.Combine(root, "local"), agyFile = Path.Combine(local, "agy", "bin", "agy.exe");
        Check(OfficialLogin.FindAntigravityCommand([root, "relative"], local) is null, "Antigravity CLI 없음");
        Directory.CreateDirectory(Path.GetDirectoryName(agyFile)!);
        File.WriteAllText(agyFile, "");
        Check(OfficialLogin.FindAntigravityCommand([root, "relative"], local) is { Window: true, Arguments: ["login"] } found && found.FileName == agyFile, "공식 설치 위치에서 Antigravity CLI를 찾음");
        var watch = Stopwatch.StartNew();
        string pid = Path.Combine(root, "pid");
        var stopping = Make("Start-Sleep 30");
        var stopped = stopping.ClaudeUsageAsync(other, default);
        SpinWait.SpinUntil(() => Calls().Length > 0, 8000);
        stopping.Stop();
        await Task.WhenAny(stopped, Task.Delay(3000));
        Check(stopped.IsCompleted, "앱을 끝내면 실행 중인 조회도 종료");
        var hung = Make("$child = Start-Process ping.exe -ArgumentList '-n 60 127.0.0.1' -WindowStyle Hidden -PassThru; Set-Content -LiteralPath '" + pid + "' -Value $child.Id; Start-Sleep 30", 4);
        var timeout = await Error(() => hung.ClaudeUsageAsync(other, default));
        bool childGone = SpinWait.SpinUntil(() => { try { using var child = Process.GetProcessById(int.Parse(File.ReadAllText(pid))); return child.HasExited; } catch (ArgumentException) { return true; } }, 3000);
        Check(timeout is { Setup: false, Login: false } && timeout.Message.Contains("응답 없음") && watch.Elapsed < TimeSpan.FromSeconds(12) && childGone, "멈춘 CLI는 제한 시간에 하위 프로그램까지 종료");
        using var cancel = new CancellationTokenSource(1500);
        bool cancelled = false;
        try { await Make("Start-Sleep 30").ClaudeUsageAsync(other, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "취소하면 바로 종료");
    }

    private static void WriteGlobalConfig(string file, string? organizationName, string? displayName, string? accountUuid, string? organizationUuid, bool padding = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var root = new Dictionary<string, object?>
        {
            // Unrelated fields that reuse the same names must not be picked up.
            ["projects"] = new Dictionary<string, object> { ["C:/synthetic"] = new { organizationName = "Wrong Nested", displayName = "Wrong Nested", history = padding ? Enumerable.Range(0, 20000).Select(i => "entry " + i).ToArray() : Array.Empty<string>() } }
        };
        if (organizationName is not null || displayName is not null || accountUuid is not null || organizationUuid is not null)
            root["oauthAccount"] = new { accountUuid, emailAddress = "synthetic.user@example.invalid", organizationUuid, organizationName, displayName, extra = new { nested = true } };
        File.WriteAllText(file, JsonSerializer.Serialize(root));
    }

    private static void CheckAccounts(string root)
    {
        // Discovery: 0 / 1 / 2 folders and CLAUDE_CONFIG_DIR duplicates.
        string home = Path.Combine(root, "home");
        string team = Path.Combine(home, ".claude"), personal = Path.Combine(home, ".claude-sky"), work = Path.Combine(root, "work-profile");
        Directory.CreateDirectory(home);
        var found = ClaudeAccounts.Discover(home, null);
        Check(found.Count == 1 && ClaudeAccounts.SamePath(found[0].Directory, team), "로그인 폴더가 없으면 기존 기본 폴더(~/.claude) 하나로 로그인 필요 표시");
        found = ClaudeAccounts.Discover(home, work);
        Check(found.Count == 1 && ClaudeAccounts.SamePath(found[0].Directory, work), "로그인 폴더가 없으면 CLAUDE_CONFIG_DIR 기본값 유지");
        Directory.CreateDirectory(personal);
        File.WriteAllText(Path.Combine(personal, ".credentials.json"), "{}");
        found = ClaudeAccounts.Discover(home, null);
        Check(found.Count == 1 && found[0].Key == "personal", "로그인 폴더가 하나면 그 폴더 하나만 사용");
        Directory.CreateDirectory(team);
        File.WriteAllText(Path.Combine(team, ".credentials.json"), "{}");
        found = ClaudeAccounts.Discover(home, null);
        Check(found.Select(account => account.Key).SequenceEqual(new[] { "team", "personal" }) &&
            found[0].ConfigFile == Path.Combine(home, ".claude.json") && found[1].ConfigFile == Path.Combine(personal, ".claude.json"),
            "두 폴더 발견 순서와 계정 설정 파일 위치(~/.claude → ~/.claude.json, 그 외 → 폴더/.claude.json)");
        Check(ClaudeAccounts.Discover(home, personal.ToUpperInvariant() + "\\").Count == 2 && ClaudeAccounts.Discover(home, team + "/").Count == 2,
            "CLAUDE_CONFIG_DIR가 기존 폴더와 같으면(대소문자·끝 구분자 무시) 중복 추가하지 않음");
        Check(ClaudeAccounts.Discover(home, work).Count == 2, "로그인하지 않은 CLAUDE_CONFIG_DIR 폴더는 추가하지 않음");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, ".credentials.json"), "{}");
        found = ClaudeAccounts.Discover(home, work);
        Check(found.Count == 3 && found[2].FallbackLabel == "work-profile" && found[2].Key.StartsWith("dir:") &&
            found[2].ConfigFile == Path.Combine(work, ".claude.json"), "다른 CLAUDE_CONFIG_DIR 로그인 폴더는 폴더 이름 라벨로 추가");
        File.Delete(Path.Combine(work, ".credentials.json"));

        // Labels: organization, display name, folder fallback, e-mail shapes and shared accounts.
        var labels = new List<string>();
        string L(ClaudeAccountInfo? info, string fallback) { var label = ClaudeAccounts.Label(info, fallback); labels.Add(label); return label; }
        Check(L(new("Synth Org", "Synth Person", null, null), "팀") == "Synth Org", "라벨은 조직명 우선");
        Check(L(new(null, "Synth Person", null, null), "팀") == "Synth Person" && L(new("  ", "Synth Person", null, null), "팀") == "Synth Person", "조직명이 없으면 표시 이름 사용");
        Check(L(ClaudeAccountInfo.Empty, "팀") == "팀" && L(null, "개인") == "개인" && L(null, "work-profile") == "work-profile", "계정 정보가 없으면 팀·개인·폴더 이름 라벨");
        Check(L(new("synthetic.user@example.invalid's Organization", "Synth Person", null, null), "개인") == "Synth Person" &&
            L(new("Synthetic User\u2019s Organization", "Synth Person", null, null), "개인") == "Synth Person" &&
            L(new("synthetic.user@example.invalid", "Synth Person", null, null), "개인") == "Synth Person", "이메일 형태·개인 조직명은 표시 이름으로 대체");
        Check(L(new("synthetic.user@example.invalid's Organization", null, null, null), "개인") == "개인" &&
            L(new("synthetic.user@example.invalid's Organization", "synthetic.user@example.invalid", null, null), "개인") == "개인", "이메일 형태 조직명에 표시 이름이 없거나 이메일이면 폴더 라벨");
        string longLabel = L(new("Synthetic Very Long Organization Name", null, null, null), "팀");
        Check(longLabel.Length <= ClaudeAccounts.MaxLabelLength && longLabel.EndsWith('…'), "긴 조직명은 칸에 맞게 말줄임");
        var pair = new[] { new ClaudeAccount(team, "팀", "team", ""), new ClaudeAccount(personal, "개인", "personal", "") };
        var shared = ClaudeAccounts.Labels(pair, new ClaudeAccountInfo?[] { new("Synth Org", null, "same-account", "org-1"), new("Synth Org", null, "SAME-ACCOUNT", "org-1") });
        labels.AddRange(shared);
        Check(shared.SequenceEqual(new[] { "Synth Org (팀)", "Synth Org (개인)" }), "같은 계정이 두 폴더에 있으면 폴더 라벨을 덧붙여 구분");
        Check(labels.All(label => !label.Contains('@')), "어떤 경우에도 라벨에 이메일(@) 미포함");

        // Streaming read of a large global config; nested look-alike fields are ignored.
        string teamConfig = Path.Combine(home, ".claude.json"), personalConfig = Path.Combine(personal, ".claude.json");
        WriteGlobalConfig(teamConfig, "Synth Team", "Team Person", "00000000-0000-4000-8000-0000000000a1", "00000000-0000-4000-8000-0000000000f1", padding: true);
        WriteGlobalConfig(personalConfig, "synthetic.user@example.invalid's Organization", "Sky", "00000000-0000-4000-8000-0000000000a2", "00000000-0000-4000-8000-0000000000f2");
        var info = ClaudeAccounts.ReadInfo(teamConfig);
        Check(info?.OrganizationName == "Synth Team" && info.DisplayName == "Team Person" && new FileInfo(teamConfig).Length > 200_000, "큰 전역 설정에서 oauthAccount 필드만 읽음");
        Check(ClaudeAccounts.ReadInfo(Path.Combine(root, "missing.json")) is null, "설정 파일이 없으면 읽기 실패로 처리해 마지막 값 유지");
        using (var locked = new FileStream(teamConfig, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            Check(ClaudeAccounts.ReadInfo(teamConfig)?.OrganizationName == "Synth Team", "Claude Code가 설정 파일을 쓰기용으로 열어도 읽기 허용");

        // Live label updates through the watcher, keeping the last good label on partial writes.
        var (sources, set) = ClaudeAccounts.CreateSources(ClaudeAccounts.Discover(home, null), new SyntheticCli(), debounce: TimeSpan.Zero);
        try
        {
            using var accountSet = set;
            Check(sources.Length == 2 && sources[0].DisplayName == "Claude · Synth Team" && sources[1].DisplayName == "Claude · Sky", "계정별 소스 생성과 라벨 적용");
            int changed = 0;
            sources[0].Changed += () => changed++;
            void Settle() { SpinWait.SpinUntil(() => set!.Dirty, 5000); set!.RefreshIfDirtyAsync().GetAwaiter().GetResult(); }
            Task.WhenAll(sources.Select(source => source.TickAsync(true))).GetAwaiter().GetResult();
            File.WriteAllText(teamConfig, "{\"oauthAccount\":{\"organizationName\":\"Half");
            Settle();
            Check(sources[0].AccountLabel == "Synth Team", "쓰는 중인 불완전한 설정 파일은 마지막 라벨 유지");
            WriteGlobalConfig(teamConfig, "Switched Org", null, "00000000-0000-4000-8000-0000000000a3", "00000000-0000-4000-8000-0000000000f1");
            Settle();
            Check(sources[0].Data is null && sources[1].Data is not null && Next(sources[0]) == default, "계정이 바뀐 폴더만 이전 수치를 지우고 바로 다시 조회");
            Check(sources[0].AccountLabel == "Switched Org" && changed > 0, "다른 계정으로 로그인하면 설정 파일 변경 감지 후 라벨과 화면 갱신 알림");
            WriteGlobalConfig(teamConfig, null, null, null, null);
            Settle();
            Check(sources[0].AccountLabel == "팀", "로그아웃(계정 정보 제거)되면 폴더 라벨로 표시");
            WriteGlobalConfig(teamConfig, "Synth Team", "Team Person", "00000000-0000-4000-8000-0000000000a1", "00000000-0000-4000-8000-0000000000f1");
            Settle();
        }
        finally { foreach (var source in sources) source.Dispose(); }
    }
}
