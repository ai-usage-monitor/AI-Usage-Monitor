using System.Text.Json;

namespace UsageMonitor;

[Flags]
internal enum CharacterDisplay { None = 0, Inside = 1, Outside = 2, Both = Inside | Outside, FreeRoam = 4, FollowMouse = 8 }

internal sealed class MonitorSettings
{
    public bool CodexEnabled { get; set; } = true;
    public bool ClaudeEnabled { get; set; } = true;
    public bool AntigravityEnabled { get; set; }
    /// <summary>Not the old GeminiEnabled: that one belonged to another way of asking.</summary>
    public bool GeminiWebEnabled { get; set; }
    public bool VisualEffects { get; set; } = true;
    /// <summary>Only the marks and their bars, as the 3D office's folded bar. null: not chosen yet, a normal start is folded.</summary>
    public bool? Folded { get; set; }
    public CharacterDisplay CharacterDisplay { get; set; } = CharacterDisplay.Inside;
    public CharacterDisplay CharacterDesktopMovement { get; set; } = CharacterDisplay.FreeRoam;
    public double CharacterTrackDistance { get; set; }
    public float? CharacterDesktopX { get; set; }
    public float? CharacterDesktopY { get; set; }
    public bool CharacterFacingLeft { get; set; }
    /// <summary>3D 소개 창을 한 번이라도 열었는지. 열기 전까지만 3D 버튼이 깜빡인다.</summary>
    public bool Office3dIntroSeen { get; set; }
    internal bool IsEnabled(ServiceKind kind) => kind switch
    {
        ServiceKind.Codex => CodexEnabled,
        ServiceKind.Claude => ClaudeEnabled,
        ServiceKind.Gemini => GeminiWebEnabled,
        _ => AntigravityEnabled
    };
    internal void SetEnabled(ServiceKind kind, bool enabled)
    {
        if (kind == ServiceKind.Codex) CodexEnabled = enabled;
        else if (kind == ServiceKind.Claude) ClaudeEnabled = enabled;
        else if (kind == ServiceKind.Gemini) GeminiWebEnabled = enabled;
        else AntigravityEnabled = enabled;
    }
    /// <summary>Per-folder Claude account toggles used only when several accounts are shown. A missing key follows ClaudeEnabled.</summary>
    public Dictionary<string, bool>? ClaudeAccounts { get; set; }
    internal bool IsClaudeAccountEnabled(string key) => ClaudeAccounts?.TryGetValue(key, out bool enabled) == true ? enabled : ClaudeEnabled;
    internal bool? ClaudeAccountSetting(string key) => ClaudeAccounts?.TryGetValue(key, out bool enabled) == true ? enabled : null;
    internal void SetClaudeAccountEnabled(string key, bool? enabled)
    {
        if (enabled is { } value) (ClaudeAccounts ??= new())[key] = value;
        else ClaudeAccounts?.Remove(key);
    }
    /// <summary>--services=claude,antigravity from the 3D office: exactly these are read, as there. Kept in the settings file.</summary>
    internal static void FollowOffice(string[] args, string? path = null)
    {
        const string prefix = "--services=";
        if (args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal)) is not { } list) return;
        var names = list[prefix.Length..].Split(',');
        var settings = Load(path);
        var changed = Enum.GetValues<ServiceKind>().Where(kind => settings.IsEnabled(kind) != names.Contains(kind.ToString().ToLowerInvariant())).ToArray();
        if (changed.Length == 0) return;
        foreach (var kind in changed) settings.SetEnabled(kind, !settings.IsEnabled(kind));
        try { settings.Save(path); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    internal bool IsEnabled(UsageSource source) =>
        source.Claude && source.AccountKey is { } key ? IsClaudeAccountEnabled(key) : IsEnabled(source.Kind);
    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageMonitor", "settings.json");

    internal static MonitorSettings Load(string? path = null)
    {
        try
        {
            using var stream = File.OpenRead(path ?? FilePath);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return new();
            var settings = document.RootElement.Deserialize<MonitorSettings>() ?? new();
            if (!document.RootElement.TryGetProperty(nameof(CharacterDesktopMovement), out _))
                settings.CharacterDesktopMovement = settings.CharacterDisplay == CharacterDisplay.FollowMouse
                    ? CharacterDisplay.FollowMouse : CharacterDisplay.FreeRoam;
            if (settings.CharacterDesktopMovement is not (CharacterDisplay.FreeRoam or CharacterDisplay.FollowMouse))
                settings.CharacterDesktopMovement = CharacterDisplay.FreeRoam;
            if (settings.CharacterDisplay == CharacterDisplay.Both) settings.CharacterDisplay = CharacterDisplay.Inside;
            return settings;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal void Save(string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, path, true);
    }
}
