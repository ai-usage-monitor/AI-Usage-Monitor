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
        var groups = new Snapshot(null, null, now, Models: [new(true, false, Q(12.5, 4.9)), new(true, true, Q(0, 166)), new(false, false, new(0, null)), new(false, true, Q(100, 20.8))]);
        string Names(Snapshot data) => string.Join(" ", MonitorForm.QuotaRows(data).Select(row => MonitorForm.ShortTitle(row.Title)));
        check(Names(max) == "5h 7d Fa" && Names(team) == "5h 7d" && Names(month) == "30d" && Names(groups) == "G 5h G 7d C 5h C 7d" && MonitorForm.QuotaRows(null).Count == 0,
            "계정이 가진 한도 수만큼 줄 표시: Max 세 줄, Team 두 줄, Codex Free 한 줄, Antigravity 네 한도");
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
        // Antigravity alone, three times as large: all four limits, some of them, one group, out of date or past the reset.
        var parts = groups.ModelLimits;
        var cases = new (string Name, ModelQuota[] Limits, int[] Bars)[]
        {
            ("four", [.. parts], [0, 1, 2, 3]), ("three", [parts[0], parts[1], parts[3]], [0, 1, 3]), ("weekly", [parts[1], parts[3]], []), ("gemini", [parts[0], parts[1]], []),
            ("expired", [parts[0] with { Quota = Q(40, -1) }, parts[1], parts[2], parts[3]], [0, 1, 2, 3])
        };
        foreach (var (name, limits, bars) in cases)
        {
            var data = new Snapshot(null, null, now, Models: limits);
            using var codex = Source(ServiceKind.Codex, null);
            using var claude = Source(ServiceKind.Claude, null);
            using var antigravity = Source(ServiceKind.Antigravity, data);
            using var form = new MonitorForm(codex, claude, false, new MonitorSettings { CodexEnabled = false, ClaudeEnabled = false, AntigravityEnabled = true, CharacterDisplay = CharacterDisplay.None }, antigravity: antigravity) { Opacity = 0 };
            typeof(UsageSource).GetProperty("Data")!.SetValue(antigravity, data);
            form.PreviewOrange(0, 1);
            check(form.DesignSize == new Size(245, MonitorForm.RowHeight), "Antigravity 칸도 다른 서비스와 같은 크기: " + name);
            form.ClientSize = new Size(form.DesignSize.Width * 3, form.DesignSize.Height * 3);
            using var image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.ClientSize));
            image.Save(Path.Combine(directory, $"antigravity-{name}.png"));
            var instance = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var tooltip = (ToolTip)typeof(MonitorForm).GetField("tooltip", instance)!.GetValue(form)!;
            typeof(MonitorForm).GetMethod("OnMouseMove", instance)!.Invoke(form, [new MouseEventArgs(MouseButtons.None, 0, 450, 80, 0)]);
            check(tooltip.GetToolTip(form) == MonitorForm.LimitDetails(data) + "\n아이콘 클릭: 연결 새로고침" && MonitorForm.LimitDetails(data).Split('\n').Length == limits.Length, "Antigravity 칸의 마우스 안내에 한도마다 한 줄: " + name);
            using var info = new ConnectionForm(new[] { codex, antigravity }, (_, _) => { });
            IEnumerable<Control> Inside(Control control) => control.Controls.Cast<Control>().SelectMany(child => Inside(child).Prepend(child));
            check(Inside(info).OfType<Label>().Count(label => label.AccessibleDescription == MonitorForm.LimitDetails(data)) == 1, "정보 창의 Antigravity 상태에도 같은 안내: " + name);
            if (bars.Length == 0) continue;
            // The left edge of each bar's outline, in the middle of its height: columns 57 apart, rows 13 apart.
            bool Bar(int slot)
            {
                float sx = image.Width / (float)form.DesignSize.Width, sy = image.Height / (float)form.DesignSize.Height;
                var pixel = image.GetPixel((int)((78.5 + slot / 2 * 57) * sx), (int)((MonitorForm.TopRoom + 20.5 + slot % 2 * 13) * sy));
                return pixel.R > 100 && pixel.G > 100 && pixel.B > 100;
            }
            check(Enumerable.Range(0, 4).All(slot => Bar(slot) == bars.Contains(slot)), "Gemini는 왼쪽, Claude·GPT는 오른쪽, 위 5시간·아래 주간, 없는 한도는 빈칸: " + name);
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
            check(form.DesignSize == new Size(193 * 5 - (states ? 0 : 60) + 52, MonitorForm.RowHeight), "서비스 칸은 같은 폭, 한도가 하나뿐인 칸만 좁음");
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
            // Folded: the marks and their bars alone.
            var open = form.ClientSize;
            form.ToggleFold();
            check(form.Folded && form.DesignSize == new Size(64, 4 + 69 * 5 + 20 + 22), "접은 세로 모드: 그림 폭만큼 좁음");
            foreach (bool vertical in new[] { true, false })
            {
                if (!vertical) form.ToggleLayout();
                foreach (bool tools in new[] { false, true })
                {
                    if (tools) form.ToggleTools();
                    form.PreviewOrange(0, 1);
                    form.ClientSize = form.DesignSize * 2;
                    using var image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                    form.DrawToBitmap(image, new Rectangle(Point.Empty, form.ClientSize));
                    image.Save(Path.Combine(directory, $"folded-{(states ? "states" : "numbers")}-{(vertical ? "v" : "h")}{(tools ? "-tools" : "")}.png"));
                    var all = new RectangleF(PointF.Empty, form.DesignSize);
                    var buttons = Enumerable.Range(tools ? 0 : 8, tools ? 11 : 3).Select(form.ButtonBounds).ToArray();
                    check(buttons.All(all.Contains) && buttons.SelectMany((a, i) => buttons.Skip(i + 1).Select(b => RectangleF.Intersect(a, b))).All(both => both.Width <= 0 || both.Height <= 0),
                        "접은 모양의 버튼은 창 안에 있고 서로 겹치지 않음");
                    if (tools) form.ToggleTools();
                }
            }
            check(form.DesignSize == new Size(8 + 56 * 5 + 20 + 28, 73), "접은 가로 모드: 그림·이름·막대만");
            form.ToggleLayout();
            form.ClientSize = form.DesignSize;
            form.ToggleFold();
            check(!form.Folded && form.ClientSize == open, "펼치면 이전 크기로 돌아옴");
            check(states ? MonitorForm.FoldedDetails(antigravity).EndsWith("CLI 설치 필요") : MonitorForm.FoldedDetails(sky) is var words && words.StartsWith("Claude · Max 5x · sky\n5시간 · 81% 남음 · ") && words.Split('\n').Length == 4,
                "접은 모양의 마우스 안내: 이름·요금제·계정과 한도마다 한 줄");
        }
    }
}
