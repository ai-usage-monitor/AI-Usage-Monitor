using UsageMonitor;

internal static class Program
{
    private static int failed;
    internal static void Check(bool passed, string name)
    {
        Console.WriteLine((passed ? "PASS " : "FAIL ") + name);
        if (!passed) failed++;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.SequenceEqual(new[] { "--character-motion" }))
        {
            CharacterVisitChecks.Run(Check);
            CharacterRoamingChecks.Run(Check);
            return failed == 0 ? 0 : 1;
        }
        if (args.SequenceEqual(new[] { "--character-pointer" }))
        {
            CharacterPointerRegressionChecks.Run(Check, physicalInput: true);
            return failed == 0 ? 0 : 1;
        }
        if (args.SequenceEqual(new[] { "--character-interaction" }))
        {
            string path = Path.Combine(Path.GetTempPath(), "AIUsageInteraction-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            try { CharacterInteractionChecks.Run(path, Check); CharacterDragChecks.Run(path, Check); CharacterPointerRegressionChecks.Run(Check); }
            finally { Directory.Delete(path, true); }
            return failed == 0 ? 0 : 1;
        }
        if (args.SequenceEqual(new[] { "--character-rendering" }))
        {
            CharacterRenderingChecks.Run(Check);
            return failed == 0 ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--characters-preview")
        {
            Directory.CreateDirectory(args[1]);
            CharacterDisplayChecks.Run(args[1], Check, capture: true);
            CharacterVisitChecks.RenderPreview(args[1]);
            return failed == 0 ? 0 : 1;
        }
        if (args.SequenceEqual(new[] { "--characters" }))
        {
            string path = Path.Combine(Path.GetTempPath(), "AIUsageCharacters-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            try { CharacterDisplayChecks.Run(path, Check); CharacterVisitChecks.Run(Check); CharacterRoamingChecks.Run(Check); CharacterRenderingChecks.Run(Check);
                CharacterInteractionChecks.Run(path, Check); CharacterDragChecks.Run(path, Check); CharacterPointerRegressionChecks.Run(Check); }
            finally { Directory.Delete(path, true); }
            return failed == 0 ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--info-preview")
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Directory.CreateDirectory(args[1]);
            InfoViewChecks.Run(args[1], Check);
            return failed == 0 ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--bars-view")
        {
            Directory.CreateDirectory(args[1]);
            QuotaRowChecks.Run(args[1], Check);
            PremiumPaletteChecks.Run(Check);
            ServiceConnectionChecks.RunClaudeAccounts(args[1], Check);
            return failed == 0 ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--cli-view")
        {
            Directory.CreateDirectory(args[1]);
            ServiceConnectionChecks.RunMissingCli(args[1], Check);
            return failed == 0 ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--office3d-view")
        {
            Directory.CreateDirectory(args[1]);
            Office3dIntroChecks.Run(args[1], Check, args[1]);
            return failed == 0 ? 0 : 1;
        }
        if (args.SequenceEqual(new[] { "--claude-login-diagnostic" }))
        {
            using var source = new UsageSource(true);
            source.RefreshAsync().GetAwaiter().GetResult();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                source.Status, source.Failed, HasUsage = source.Data is not null,
                FiveHourRemaining = source.Data?.FiveHour?.Remaining, WeeklyRemaining = source.Data?.Weekly?.Remaining
            }));
            return 0;
        }
        string directory = Path.Combine(Path.GetTempPath(), "AIUsageRefresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            CheckRefreshAsync(directory).GetAwaiter().GetResult();
            ServiceConnectionChecks.Run(directory, Check);
            CheckBundledCommand(directory);
            CheckRefreshControls(directory);
            PremiumPaletteChecks.Run(Check);
            QuotaRowChecks.Run(directory, Check);
            InfoViewChecks.Run(directory, Check);
            UpdateNoticeViewChecks.Run(directory, Check);
            Office3dIntroChecks.Run(directory, Check);
            ResponsivenessChecks.Run(Check);
            CharacterDisplayChecks.Run(directory, Check);
            CharacterVisitChecks.Run(Check);
            CharacterRoamingChecks.Run(Check);
            CharacterRenderingChecks.Run(Check);
            CharacterInteractionChecks.Run(directory, Check);
            CharacterDragChecks.Run(directory, Check);
            CharacterPointerRegressionChecks.Run(Check);
            ServiceConnectionChecks.RunMissingCli(directory, Check);
            ServiceConnectionChecks.RunClaudeAccounts(directory, Check);
        }
        finally { Directory.Delete(directory, true); }
        Console.WriteLine($"RESULT failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static async Task CheckRefreshAsync(string directory)
    {
        var handler = new SyntheticCli();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.Usage = (_, _) => pending.Task;
        using var source = new UsageSource(true, handler, directory);
        Task automatic = source.TickAsync(true);
        Task manual = source.RefreshAsync();
        Check(ReferenceEquals(manual, source.RefreshAsync()) && source.Refreshing, "중복 새로고침은 같은 작업을 공유");
        await Task.Run(() => SpinWait.SpinUntil(() => handler.Calls == 1, 3000));
        handler.Usage = (_, _) => Task.FromResult(SyntheticCli.Usage29);
        pending.SetResult(SyntheticCli.Usage29);
        await automatic;
        await manual;
        Check(source.Data is not null && !source.Refreshing && source.Status.Contains("연결 확인됨"),
            "진행 중 자동 조회를 기다린 뒤 사용량을 다시 확인하고 회전 상태 종료");
        int before = handler.Calls;
        await source.RefreshAsync();
        Check(handler.Calls == before + 1, "수동 새로고침은 자동 조회 대기 간격과 무관하게 즉시 조회");
        source.SetEnabled(false);
        before = handler.Calls;
        await source.RefreshAsync();
        Check(handler.Calls == before && !source.Refreshing && source.Status == "비활성", "비활성 서비스는 새로고침하지 않음");
    }

    private static void CheckRefreshControls(string directory)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var codex = new UsageSource(false);
        var handler = new SyntheticCli();
        using var claude = new UsageSource(true, handler, directory);
        using var monitor = new MonitorForm(codex, claude, false, new MonitorSettings { CodexEnabled = false });
        using var dialog = new ConnectionForm(new[] { codex, claude }, monitor.SetServiceEnabled);
        var refreshes = dialog.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<Button>()
            .Where(button => button.AccessibleName?.EndsWith("새로고침") == true).ToArray();
        Check(refreshes.Length == 2 && refreshes.All(button => button.Text.Length == 0), "연결 관리의 새로고침 버튼은 잘리는 글자 대신 아이콘 표시");
        monitor.Opacity = 0;
        monitor.Show();
        Application.DoEvents();
        int before = handler.Calls;
        MonitorForm.SendMessage(monitor.Handle, 0x201, (IntPtr)1, (IntPtr)((17 << 16) | 36));
        Pump(() => !claude.Refreshing);
        Check(handler.Calls == before + 1 && claude.Status.Contains("연결 확인됨"), "Claude 아이콘 클릭이 드래그 대신 실제 새로고침을 실행");
        using (var nameFirst = new Bitmap(monitor.Width, monitor.Height))
        using (var nameSecond = new Bitmap(monitor.Width, monitor.Height))
        {
            monitor.PreviewOrange(.5, 0);
            monitor.DrawToBitmap(nameFirst, monitor.ClientRectangle);
            monitor.PreviewOrange(.5, .3);
            monitor.DrawToBitmap(nameSecond, monitor.ClientRectangle);
            bool nameChanged = false;
            for (int y = 30; y < 46; y++) for (int x = 5; x < 67; x++)
                if (nameFirst.GetPixel(x, y) != nameSecond.GetPixel(x, y)) nameChanged = true;
            Check(nameChanged, "서비스 이름 글자가 순차적으로 움직이는 물결 프레임 표시");
        }
        var pending = new TaskCompletionSource<string>();
        handler.Usage = (_, _) => pending.Task;
        Task refreshing = claude.RefreshAsync();
        Application.DoEvents();
        using var first = new Bitmap(monitor.Width, monitor.Height);
        using var second = new Bitmap(monitor.Width, monitor.Height);
        monitor.DrawToBitmap(first, monitor.ClientRectangle);
        bool changed = false;
        for (int wait = 0; wait < 2; wait++)
        {
            Thread.Sleep(160);
            monitor.DrawToBitmap(second, monitor.ClientRectangle);
            for (int y = 4; y < 29; y++) for (int x = 21; x < 51; x++)
                if (first.GetPixel(x, y) != second.GetPixel(x, y)) changed = true;
        }
        Check(changed && claude.Refreshing, "실제 조회 대기 중 그림의 투명도가 변함");
        pending.SetResult(SyntheticCli.Usage29);
        Pump(() => refreshing.IsCompleted);
        dialog.Opacity = 0;
        dialog.Show();
        Application.DoEvents();
        before = handler.Calls;
        handler.Usage = (_, _) => Task.FromResult(SyntheticCli.Usage29);
        refreshes.Single(button => button.AccessibleName == "Claude 새로고침").PerformClick();
        Pump(() => !claude.Refreshing);
        Check(handler.Calls == before + 1, "연결 관리 새로고침 버튼이 같은 서비스 조회를 실행");
        Check(!refreshes.Single(button => button.AccessibleName == "Codex 새로고침").Enabled, "비활성 서비스의 새로고침 버튼 비활성화");
        dialog.Close();
        before = handler.Calls;
        monitor.ShowConnections();
        var opened = Application.OpenForms.OfType<ConnectionForm>().Single();
        opened.Opacity = 0;
        Pump(() => !claude.Refreshing);
        Check(handler.Calls == before + 1, "서비스 연결 관리 열기도 활성 서비스의 같은 새로고침을 실행");
        opened.Close();
        monitor.Close();
    }

    private static void Pump(Func<bool> finished)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!finished() && watch.Elapsed < TimeSpan.FromSeconds(5))
        { Application.DoEvents(); Thread.Sleep(1); }
        if (!finished()) throw new TimeoutException("합성 UI 작업이 완료되지 않았습니다.");
    }

    private static void CheckBundledCommand(string directory)
    {
        foreach (string version in new[] { "2.1.314", "2.1.321", "2.1.322-beta" })
        {
            string build = Path.Combine(directory, "Claude-Data", "claude_fixture", "claude-code", version, "synthetic-build");
            Directory.CreateDirectory(build);
            File.WriteAllBytes(Path.Combine(build, "claude.exe"), Array.Empty<byte>());
        }
        var command = OfficialLogin.FindDesktopClaudeCommand(directory);
        Check(command is not null && command.FileName.Contains("2.1.321") && command.Arguments.SequenceEqual(new[] { "auth", "login" }),
            "별도 구형 npm 대신 Desktop에 포함된 지원 안정 버전 Code 탐색");
    }
}
