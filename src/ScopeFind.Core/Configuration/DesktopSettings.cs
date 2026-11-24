using System;

namespace ScopeFind.Core.Configuration;

public enum DisplayTheme { System, Light, Dark }

public sealed record HistoryPolicy(int Days = 90, int Limit = 100)
{
    public static HistoryPolicy Default { get; } = new();

    internal HistoryPolicy Validate()
    {
        // At 250 entries even fully escaped 2,048-character queries fit the history file limit.
        if (Days is < 1 or > 3650 || Limit is < 1 or > 250)
            throw new ArgumentException("历史保留天数必须在 1–3650 之间，保留条数必须在 1–250 之间。");
        return this;
    }
}

public sealed record ShortcutSettings(string ShowWindow = "", string FocusSearch = "Ctrl+F", string Options = "Ctrl+P",
    string AdvancedSearch = "Ctrl+Shift+S", string History = "Ctrl+H", string Refresh = "F5")
{
    public static ShortcutSettings Default { get; } = new();

    internal void Validate()
    {
        foreach (var text in new[] { ShowWindow, FocusSearch, Options, AdvancedSearch, History, Refresh })
            if (text is null || text.Length > 64 || Array.Exists(text.ToCharArray(), char.IsControl))
                throw new ArgumentException("快捷键设置过长或包含控制字符。");
        // Platform key names and collisions are validated by the desktop host.
    }
}

public sealed record DesktopSettings
{
    public static DesktopSettings Default { get; } = new();
    public DisplayTheme Theme { get; init; }
    public bool CompactRows { get; init; } = true;
    public bool AlwaysOnTop { get; init; }
    public bool ShowMetadata { get; init; }
    public bool ShowTrayIcon { get; init; }
    public bool CloseToTray { get; init; }
    public bool LiveSearch { get; init; } = true;
    public bool RecordHistory { get; init; }
    public HistoryPolicy History { get; init; } = HistoryPolicy.Default;
    public ShortcutSettings Shortcuts { get; init; } = ShortcutSettings.Default;

    public static DesktopSettings FromLegacy(SearchPreferences preferences) => Default with
    {
        AlwaysOnTop = preferences.AlwaysOnTop,
        ShowMetadata = preferences.ShowMetadata,
        RecordHistory = preferences.RecordHistory
    };

    internal void Validate()
    {
        if (!Enum.IsDefined(Theme)) throw new ArgumentException("界面主题无效。");
        History.Validate();
        Shortcuts.Validate();
    }
}
