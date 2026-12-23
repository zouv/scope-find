using System;
using System.Collections.Generic;
using System.Windows.Input;
using ScopeFind.Core.Configuration;

namespace ScopeFind.App;

internal enum DesktopAction { FocusSearch, Options, AdvancedSearch, History, Refresh }

internal readonly record struct ShortcutGesture(ModifierKeys Modifiers, Key Key)
{
    internal static ShortcutGesture? Parse(string text, bool global = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        foreach (var part in parts.AsSpan(0, parts.Length - 1))
        {
            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ModifierKeys.Control, "ALT" => ModifierKeys.Alt,
                "SHIFT" => ModifierKeys.Shift, _ => ModifierKeys.None
            };
            if (modifier == ModifierKeys.None || (modifiers & modifier) != 0) throw Invalid();
            modifiers |= modifier;
        }
        var last = parts[^1].ToUpperInvariant();
        Key key;
        if (last.Length == 1 && last[0] is >= 'A' and <= 'Z') key = Key.A + (last[0] - 'A');
        else if (last.Length == 1 && last[0] is >= '0' and <= '9') key = Key.D0 + (last[0] - '0');
        else if (last == "SPACE") key = Key.Space;
        else if (!last.StartsWith('F') || !Enum.TryParse(last, out key) || key is < Key.F1 or > Key.F12) throw Invalid();
        var function = key is >= Key.F1 and <= Key.F12;
        if (global && (modifiers == ModifierKeys.None || key == Key.F12) ||
            !function && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) throw Invalid();
        return new(modifiers, key);

        static ArgumentException Invalid() => new("请使用 Ctrl、Alt、Shift 与字母、数字、Space 或 F1–F12 的组合；全局键需要修饰键且不能使用 F12。");
    }

    public override string ToString() =>
        ((Modifiers & ModifierKeys.Control) != 0 ? "Ctrl+" : "") +
        ((Modifiers & ModifierKeys.Alt) != 0 ? "Alt+" : "") +
        ((Modifiers & ModifierKeys.Shift) != 0 ? "Shift+" : "") +
        (Key is >= Key.D0 and <= Key.D9 ? (Key - Key.D0).ToString(System.Globalization.CultureInfo.InvariantCulture) : Key.ToString());

    internal static bool TryCapture(ModifierKeys modifiers, Key key, out ShortcutGesture gesture)
    {
        gesture = default;
        if ((modifiers & ~(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) != ModifierKeys.None) return false;
        var supported = key is (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or (>= Key.F1 and <= Key.F12) or Key.Space;
        if (!supported) return false;
        gesture = new(modifiers, key);
        return true;
    }
}

internal sealed class DesktopShortcuts
{
    private static readonly HashSet<ShortcutGesture> Reserved = new(ParseReserved());
    private readonly Dictionary<ShortcutGesture, DesktopAction> actions = [];
    private readonly Dictionary<DesktopAction, ShortcutGesture> gestures = [];
    internal ShortcutGesture? Global { get; private set; }

    internal static DesktopShortcuts Build(ShortcutSettings settings)
    {
        var result = new DesktopShortcuts { Global = Read(settings.ShowWindow, "唤起主窗口", global: true) };
        if (result.Global is { } global && Reserved.Contains(global))
            throw new ArgumentException($"唤起主窗口：{global} 已由系统、编辑或应用固定命令使用。");
        Add(settings.FocusSearch, DesktopAction.FocusSearch, "聚焦搜索框");
        Add(settings.Options, DesktopAction.Options, "打开选项");
        Add(settings.AdvancedSearch, DesktopAction.AdvancedSearch, "高级搜索");
        Add(settings.History, DesktopAction.History, "搜索历史");
        Add(settings.Refresh, DesktopAction.Refresh, "校准索引");
        return result;

        void Add(string text, DesktopAction action, string label)
        {
            if (Read(text, label) is not { } gesture) return;
            if (Reserved.Contains(gesture) || gesture == result.Global || !result.actions.TryAdd(gesture, action))
                throw new ArgumentException($"{label}：{gesture} 与其他快捷键或固定命令冲突。");
            result.gestures.Add(action, gesture);
        }

        static ShortcutGesture? Read(string text, string label, bool global = false)
        {
            try { return ShortcutGesture.Parse(text, global); }
            catch (ArgumentException ex) { throw new ArgumentException(label + "：" + ex.Message, ex); }
        }
    }

    internal bool TryGetAction(ModifierKeys modifiers, Key key, out DesktopAction action) => actions.TryGetValue(new(modifiers, key), out action);
    internal string Label(DesktopAction action) => gestures.TryGetValue(action, out var gesture) ? gesture.ToString() : "";

    private static IEnumerable<ShortcutGesture> ParseReserved()
    {
        // Fixed actions, standard editor commands, and menu accelerators must still reach WPF.
        foreach (var text in new[] { "Alt+F4", "Alt+Space", "Alt+F", "Alt+E", "Alt+V", "Alt+S", "Alt+B", "Alt+I", "Alt+T", "Alt+H",
            "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Y", "Ctrl+Z", "Ctrl+Shift+Z", "Ctrl+Shift+C", "Ctrl+O", "Ctrl+E", "Ctrl+D",
            "Ctrl+Shift+F", "Ctrl+Shift+B" })
            yield return ShortcutGesture.Parse(text)!.Value;
    }
}
