using System.Text.Json;
using UsageMonitor;

int failed = 0;
void Check(bool value, string name)
{
    Console.WriteLine((value ? "PASS " : "FAIL ") + name);
    if (!value) failed++;
}
Snapshot Codex(string json)
{
    using var document = JsonDocument.Parse(json);
    return UsageParser.Codex(document.RootElement, DateTimeOffset.UtcNow);
}
string? Claude(string json)
{
    using var document = JsonDocument.Parse(json);
    return UsageParser.ClaudePlan(document.RootElement);
}
Check(Codex("""{"rateLimits":{"planType":"plus"}}""").PlanLabel == "Plus", "Codex Plus uses explicit response plan");
Check(Codex("""{"rateLimits":{"planType":"pro"}}""") is { PlanLabel: "Pro", CodexPro: true }, "Codex Pro preserves existing behavior");
Check(Codex("""{"rateLimits":{"planType":"prolite"}}""").PlanLabel == "Pro Lite", "Codex Pro Lite remains distinct");
Check(Codex("""{"rateLimits":{"planType":"future"}}""").PlanLabel is null, "Unknown Codex plan stays unknown");
Check(Codex("{}").PlanLabel is null, "Missing Codex plan stays unknown");
Check(Codex("""{"rateLimits":{"planType":"free","primary":{"usedPercent":0,"windowDurationMins":43200,"resetsAt":1799812281},"secondary":null}}""")
    is { FiveHour: null, Weekly.Remaining: 100, SecondaryLabel: "월간", PlanLabel: "Free", CodexPro: false },
    "Codex Free 30-day window is shown as monthly quota");
Check(Codex("""{"rateLimits":{"primary":{"usedPercent":31,"windowDurationMins":10080},"secondary":{"usedPercent":1,"windowDurationMins":300}}}""")
    is { FiveHour.Remaining: 99, Weekly.Remaining: 69, PrimaryLabel: null, SecondaryLabel: null },
    "Codex 5-hour and weekly windows keep default labels");
Check(Claude("""{"subscriptionType":"max","planTier":"max_20x"}""") == "Max 20x", "Claude explicit Max tier");
Check(Claude("""{"subscriptionType":"max"}""") == "Max", "Claude Max without multiplier does not guess");
Check(Claude("""{"subscriptionType":"pro"}""") == "Pro", "Claude Pro metadata");
Check(Claude("""{"planTier":"max_20x"}""") is null, "Claude multiplier cannot imply subscription");
Check(Claude("""{"subscriptionType":"future"}""") is null, "Unknown Claude subscription stays unknown");
Console.WriteLine($"RESULT failed={failed}");
return failed == 0 ? 0 : 1;
