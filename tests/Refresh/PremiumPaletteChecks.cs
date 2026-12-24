using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using UsageMonitor;

internal static class PremiumPaletteChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var context = SynchronizationContext.Current;
        try { RunChecks(check); }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
    }

    private static void RunChecks(Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var classifier = typeof(MonitorForm).GetMethod("UsesPremiumPalette", flags);
        check(classifier is not null, "프리미엄 팔레트 등급 분류 제공");
        if (classifier is not null)
        {
            bool Premium(ServiceKind kind, Snapshot? data) => (bool)classifier.Invoke(null, new object?[] { kind, data })!;
            foreach (var kind in Enum.GetValues<ServiceKind>()) check(!Premium(kind, null), kind + " 미확인 등급은 표준 팔레트");
            foreach (string plan in new[] { "Pro", "Pro Lite" })
                check(Premium(ServiceKind.Codex, Data(plan, true)), "Codex " + plan + " 프리미엄 팔레트");
            foreach (string plan in new[] { "Free", "Plus", "Team", "Enterprise" })
                check(!Premium(ServiceKind.Codex, Data(plan)), "Codex " + plan + " 표준 팔레트");
            foreach (string plan in new[] { "Max", "Max 5x", "Max 20x" })
                check(Premium(ServiceKind.Claude, Data(plan)), "Claude " + plan + " 프리미엄 팔레트");
            foreach (string plan in new[] { "Free", "Pro", "Team", "Enterprise", "Maximus", "" })
                check(!Premium(ServiceKind.Claude, Data(plan)), "Claude " + plan + " 표준 팔레트");
            check(!Premium(ServiceKind.Antigravity, Data("Ultra", true)), "Antigravity는 이번 프리미엄 팔레트 대상 아님");
        }
        var proFill = typeof(MonitorForm).GetMethod("ProFill", flags)!;
        // 다섯 번째 인자는 1.3.13에서 추가된 진홍(모델별 한도) 여부다. 잔량별 무지개 유지는 아래에서 실제로 그려 확인한다.
        Color[] full;
        using (var brush = (LinearGradientBrush)proFill.Invoke(null, new object[] { 0f, 0f, 198f, MonitorForm.RemainingColor(100, false), false })!)
            full = brush.InterpolationColors.Colors;
        check(full.Length >= 5 && full.Any(c => c.B > 200 && c.R < 150)
            && full.Any(c => c.R > 200 && c.B > 200), "프리미엄 팔레트 청록·보라·분홍 유지");
        foreach (bool claude in new[] { false, true })
            check(new[] { 100d, 70, 50, 30, 10 }.Select(value => MonitorForm.RemainingColor(value, claude).ToArgb()).Distinct().Count() == 5,
                (claude ? "Claude" : "Codex") + " 표준 잔량 5색 단계 유지");

        using var codex = new UsageSource(false);
        using var claudeSource = new UsageSource(true);
        var settings = new MonitorSettings();
        using var form = new MonitorForm(codex, claudeSource, false, settings);
        foreach (var kind in new[] { ServiceKind.Codex, ServiceKind.Claude })
        {
            using var high = Render(form, settings, kind, true, 100, false, 0);
            foreach (int remaining in new[] { 70, 50, 30, 20, 10 })
            {
                using var reduced = Render(form, settings, kind, true, remaining, false, 0);
                bool same = true;
                foreach (float fraction in new[] { .2f, .4f, .6f, .8f })
                {
                    float length = Bar * remaining / 100f;
                    int smallX = Left + (int)(length * fraction);
                    float actualFraction = (smallX + .5f - Left) / length;
                    int largeX = Math.Clamp((int)Math.Round(Left + Bar * actualFraction - .5f), Left + 1, Left + Bar - 1);
                    var a = high.GetPixel(largeX, 8);
                    var b = reduced.GetPixel(smallX, 8);
                    if (Math.Abs(a.R - b.R) > 24 || Math.Abs(a.G - b.G) > 24 || Math.Abs(a.B - b.B) > 24)
                        Console.WriteLine($"{kind} {remaining}% fraction={actualFraction:F3}: full={a.R},{a.G},{a.B}, reduced={b.R},{b.G},{b.B}");
                    same &= Math.Abs(a.R - b.R) <= 24 && Math.Abs(a.G - b.G) <= 24 && Math.Abs(a.B - b.B) <= 24;
                }
                check(same, kind + $" 프리미엄 {remaining}% 바의 무지개 색 유지");
            }
            double standard = WhiteCoverage(form, settings, kind, false);
            double premium = WhiteCoverage(form, settings, kind, true);
            Console.WriteLine($"{kind}: normalized white coverage standard={standard:F4}, premium={premium:F4}");
            check(premium > 0 && standard < premium * .75, kind + " 표준 빛물결은 프리미엄 대비 75% 미만");
        }
    }

    // The bar of a 309 px line, inside its outline: long enough to compare colours pixel by pixel.
    private const int Left = 25, Bar = 198;

    private static Snapshot Data(string plan, bool codexPro = false) => new(null, null, DateTimeOffset.UtcNow, CodexPro: codexPro, PlanLabel: plan);

    private static readonly MethodInfo drawQuota = typeof(MonitorForm).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
        .Single(method => method.Name == "DrawQuota" && method.GetParameters().Length == 11);

    private static Bitmap Render(MonitorForm form, MonitorSettings settings, ServiceKind kind, bool premium, int remaining, bool effects, double time)
    {
        settings.VisualEffects = effects;
        form.PreviewOrange(0, time);
        var bitmap = new Bitmap(320, 50);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.FromArgb(32, 38, 46));
        drawQuota.Invoke(form, new object?[] { graphics, new Quota(100 - remaining, null), 0, 0, "잔량", kind, false, 309, premium, false, false });
        return bitmap;
    }

    private static double WhiteCoverage(MonitorForm form, MonitorSettings settings, ServiceKind kind, bool premium)
    {
        double total = 0;
        int count = 0;
        using var baseline = Render(form, settings, kind, premium, 100, false, 0);
        foreach (double phase in new[] { 0d, .4, .8, 1.2, 1.6, 2 })
        {
            using var animated = Render(form, settings, kind, premium, 100, true, phase);
            for (int y = 6; y <= 11; y++)
                for (int x = Left + 2; x < Left + Bar - 1; x++)
                {
                    Color a = baseline.GetPixel(x, y), b = animated.GetPixel(x, y);
                    foreach (var pair in new[] { (a.R, b.R), (a.G, b.G), (a.B, b.B) })
                        if (pair.Item1 < 235)
                        {
                            total += Math.Clamp((pair.Item2 - pair.Item1) / (double)(255 - pair.Item1), 0, 1);
                            count++;
                        }
                }
        }
        return total / count;
    }
}
