using System.Drawing;
using UsageMonitor;

/// <summary>One line per limit in a panel, as the 3D office's bar. Made-up numbers.</summary>
internal static class QuotaRowChecks
{
    internal static void Run(string directory, Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        Quota Q(double used, double hours) => new(used, now.AddHours(hours).AddSeconds(30));
        var max = new Snapshot(Q(19, 3.6), Q(31, 142), now, PlanLabel: "Max 5x", Scoped: [new("Fable", Q(10, 142))]);
        var team = new Snapshot(Q(13, 2.1), Q(31, 98), now, PlanLabel: "Team");
        var month = new Snapshot(null, Q(1, 500), now, SecondaryLabel: "월간", PlanLabel: "Free");
        var groups = new Snapshot(Q(0, 100), Q(100, 20), now, "Gemini", "Claude·GPT");
        string Names(Snapshot data) => string.Join(" ", MonitorForm.QuotaRows(data).Select(row => MonitorForm.ShortTitle(row.Title)));
        check(Names(max) == "5h 7d Fa" && Names(team) == "5h 7d" && Names(month) == "30d" && Names(groups) == "Gem C·G" && MonitorForm.QuotaRows(null).Count == 0,
            "계정이 가진 한도 수만큼 줄 표시: Max 세 줄, Team 두 줄, Codex Free 한 줄");
        check(MonitorForm.ShortCountdown(now.AddHours(142.01)) == "5d22h" && MonitorForm.ShortCountdown(now.AddHours(3.61)) == "3h36m" &&
            MonitorForm.ShortCountdown(now.AddSeconds(30)) == "1m" && MonitorForm.ShortCountdown(now.AddSeconds(-1)) == "확인 중" && MonitorForm.ShortCountdown(null) == "", "초기화까지 남은 시간을 짧게 표시");

        UsageSource Source(ServiceKind kind, Snapshot? data, string? account = null, string? status = null)
        {
            var source = new UsageSource(kind, new SyntheticCli(), directory) { GeminiUsage = (_, _) => Task.FromResult((data!, now.AddHours(1))) };
            if (account is not null) source.SetAccountLabel(account);
            typeof(UsageSource).GetProperty("Data")!.SetValue(source, data);
            if (status is not null) { typeof(UsageSource).GetProperty("Status")!.SetValue(source, status); typeof(UsageSource).GetProperty("Failed")!.SetValue(source, true); }
            return source;
        }
        foreach (bool states in new[] { false, true })
        {
            using var codex = Source(ServiceKind.Codex, states ? null : month, null, states ? "연결 실패 · 자동 재시도" : null);
            using var sky = Source(ServiceKind.Claude, states ? null : max, "sky", states ? "로그인 필요" : null);
            using var other = Source(ServiceKind.Claude, team, "team", states ? "연결 실패 · 자동 재시도" : null);
            using var antigravity = Source(ServiceKind.Antigravity, states ? null : groups, null, states ? "CLI 설치 필요" : null);
            using var gemini = Source(ServiceKind.Gemini, states ? null : new Snapshot(Q(34, 2.6), Q(2, 143), now), null, states ? "화면을 읽지 못함" : null);
            using var form = new MonitorForm(codex, sky, false, new MonitorSettings { AntigravityEnabled = true, GeminiWebEnabled = true, CharacterDisplay = CharacterDisplay.None },
                antigravity: antigravity, additionalClaude: [other], gemini: gemini) { Opacity = 0 };
            foreach (var (source, data) in new[] { (codex, states ? null : month), (sky, states ? null : max), (other, team), (antigravity, states ? null : groups), (gemini, states ? null : new Snapshot(Q(34, 2.6), Q(2, 143), now)) })
                typeof(UsageSource).GetProperty("Data")!.SetValue(source, data);
            check(form.DesignSize == new Size(290 * 5 + 30, MonitorForm.RowHeight), "서비스 칸은 한도 수와 관계없이 같은 폭");
            foreach (bool vertical in new[] { false, true })
            {
                if (vertical) form.ToggleLayout();
                form.PreviewOrange(0, 1);
                form.ClientSize = form.DesignSize;
                using var image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, form.ClientSize));
                image.Save(Path.Combine(directory, $"bars-{(states ? "states" : "numbers")}-{(vertical ? "v" : "h")}.png"));
                if (!vertical) continue;
                // Where the logos were: each service's drawn mark, resting while nothing is done with it.
                float scale = image.Width / (float)form.DesignSize.Width;
                bool Drawn(int panel)
                {
                    var box = MonitorForm.MarkBounds(new Rectangle(0, panel * MonitorForm.RowHeight + MonitorForm.TopRoom, 0, 0));
                    int count = 0;
                    for (int y = (int)((box.Top + 3) * scale); y < (int)((box.Bottom - 2) * scale); y++)
                        for (int x = (int)(box.Left * scale); x < (int)(box.Right * scale); x++)
                            if (image.GetPixel(x, y).ToArgb() != form.BackColor.ToArgb()) count++;
                    return count > 100 * scale * scale;
                }
                check(Enumerable.Range(0, 5).All(Drawn), "로고 자리에 서비스마다 직접 만든 그림");
            }
        }
    }
}
