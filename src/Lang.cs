using System.Globalization;
using System.Text;

namespace UsageMonitor;

/// <summary>
/// Korean or English. Statuses, account and limit labels are stored and compared in Korean; <see cref="Show"/> translates them
/// where they are shown. The choice is in a file shared with the 3D office.
/// </summary>
internal static class Lang
{
    internal static bool English;
    internal static string T(string ko, string en) => English ? en : ko;

    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgentMonitoring", "language.txt");
    /// <summary>The file the running app follows. null (checks and tests): the language is neither re-read nor saved.</summary>
    internal static string? Follow = null;

    /// <summary>"ko" or "en" from the file; without one, the Windows display language.</summary>
    internal static void Load(string? path = null)
    {
        string value = "";
        try { value = File.ReadAllText(path ?? FilePath).Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        English = value == "en" || value != "ko" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ko";
    }

    internal static bool Save(bool english, string? path = null)
    {
        path ??= FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, english ? "en" : "ko", new UTF8Encoding(false));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static readonly Dictionary<string, string> Words = new()
    {
        ["연결 중"] = "Connecting…",
        ["비활성"] = "Off",
        ["브라우저 로그인 대기 중"] = "Waiting for sign-in",
        ["로그인·사용량 확인 중"] = "Checking sign-in and usage…",
        ["연결 확인됨"] = "Connected",
        ["방금 갱신"] = "updated just now",
        ["자동 갱신"] = "Auto-updating",
        ["데이터 확인 필요"] = "Unreadable data",
        ["연결 실패"] = "Connection failed",
        ["조회 실패"] = "Request failed",
        ["자동 재시도"] = "retrying",
        ["CLI 실행 실패"] = "CLI did not start",
        ["CLI 응답 없음"] = "CLI not responding",
        ["CLI 설치 필요"] = "Install CLI",
        ["CLI 업데이트 필요"] = "Update CLI",
        ["요금제 정보 없음"] = "Plan unknown",
        ["한도 정보 없음"] = "No limit info",
        ["로그인 필요"] = "Sign in needed",
        ["확인 중"] = "Checking…",
        ["화면을 읽지 못함"] = "Can't read the page",
        ["브라우저를 열지 못함"] = "Can't open the browser",
        ["로그인 절차 완료"] = "Sign-in finished",
        ["5시간"] = "5-hour",
        ["주간"] = "Weekly",
        ["월간"] = "Monthly",
        ["Gemini 5시간"] = "Gemini 5 hours",
        ["Gemini 주간"] = "Gemini weekly",
        ["Claude·GPT 5시간"] = "Claude·GPT 5 hours",
        ["Claude·GPT 주간"] = "Claude·GPT weekly",
        ["팀"] = "Team",
        ["개인"] = "Personal"
    };

    /// <summary>A stored Korean text as shown now; unknown text stays as it is. "A · B" is translated part by part.</summary>
    internal static string Show(string text)
    {
        if (!English) return text;
        if (Words.TryGetValue(text, out var word)) return word;
        if (text.Contains(" · ")) return string.Join(" · ", text.Split(" · ").Select(Show));
        // "Org (팀)": the folder label added when two folders hold one account.
        foreach (var label in new[] { "팀", "개인" })
            if (text.EndsWith(" (" + label + ")")) return text[..^(label.Length + 3)] + " (" + Words[label] + ")";
        return text;
    }
}
