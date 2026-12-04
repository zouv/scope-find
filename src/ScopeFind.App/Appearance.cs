using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ScopeFind.Core.Configuration;

namespace ScopeFind.App;

internal static class Appearance
{
    private const int DwmUseImmersiveDarkMode = 20;
    private static readonly ConditionalWeakTable<Application, Palette> Applied = new();
    private static readonly string[] Keys = ["SfBase", "SfSurface", "SfSubtle", "SfStroke", "SfText", "SfMuted", "SfAccent", "SfAccentWash", "SfHover", "SfDisabled",
        "SfSyntaxKey", "SfSyntaxValue", "SfSyntaxOp"];
    private static readonly uint[] Light = [0xF3F6FA, 0xFFFFFF, 0xF7F9FC, 0xD8E2EC, 0x16283C, 0x465F78, 0x096583, 0xE5F3F8, 0xEAF1F8, 0x586D82,
        0x0B6E8C, 0x8A4B00, 0x6B3FA0];
    private static readonly uint[] Dark = [0x151C26, 0x1C2532, 0x212D3C, 0x39495C, 0xEBF2F9, 0xB2C5D9, 0x81DEF2, 0x1D3B4B, 0x29394B, 0x889CAF,
        0x7FD7F0, 0xF2C879, 0xD6A8F5];

    internal static void Apply(DisplayTheme setting)
    {
        if (Application.Current is not { } app) return;
        var highContrast = SystemParameters.HighContrast;
        var dark = !highContrast && (setting == DisplayTheme.Dark || setting == DisplayTheme.System && SystemUsesDark());
        var prior = Applied.TryGetValue(app, out var existing) ? existing : null;
        if (prior?.HighContrast == highContrast && prior.Dark == dark) return;

        var dictionary = new ResourceDictionary();
        if (!highContrast)
        {
            var theme = dark ? "Dark" : "Light";
            dictionary.MergedDictionaries.Add(new() { Source = new($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{theme}.xaml") });
            var colors = dark ? Dark : Light;
            for (var i = 0; i < colors.Length; i++) dictionary.Add(Keys[i], Brush(colors[i]));
            dictionary.Add("SfAccentOnWash", dictionary["SfAccent"]);
            dictionary.Add("DataGridHeaderBackground", dictionary["SfSubtle"]);
        }
        else
        {
            Brush[] colors = [SystemColors.ControlBrush, SystemColors.WindowBrush, SystemColors.WindowBrush, SystemColors.WindowTextBrush,
                SystemColors.WindowTextBrush, SystemColors.WindowTextBrush, SystemColors.WindowTextBrush, SystemColors.HighlightBrush, SystemColors.WindowBrush,
                SystemColors.GrayTextBrush, SystemColors.HighlightBrush, SystemColors.WindowTextBrush, SystemColors.WindowTextBrush];
            for (var i = 0; i < colors.Length; i++) dictionary.Add(Keys[i], colors[i]);
            dictionary.Add("SfAccentOnWash", SystemColors.HighlightTextBrush);
        }
        // An explicit style bypasses WPF's implicit Fluent style. Base the compact
        // option controls on the current theme, with a native fallback in high contrast.
        var check = new Style(typeof(CheckBox), highContrast ? null : dictionary[typeof(CheckBox)] as Style);
        check.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 8)));
        check.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 20d));
        check.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
        check.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 0, 0)));
        check.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        check.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("SfText")));
        check.Triggers.Add(new Trigger
        {
            Property = UIElement.IsEnabledProperty, Value = false,
            Setters = { new Setter(Control.ForegroundProperty, new DynamicResourceExtension("SfDisabled")) }
        });
        dictionary.Add("SfOptionCheck", check);
        var merged = app.Resources.MergedDictionaries;
        if (prior is null) merged.Insert(0, dictionary);
        else merged[merged.IndexOf(prior.Dictionary)] = dictionary;
        Applied.Remove(app);
        Applied.Add(app, new(dictionary, dark, highContrast));
        foreach (Window window in app.Windows) UpdateCaption(window);
    }

    internal static void UpdateCaption(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || Application.Current is not { } app ||
            !Applied.TryGetValue(app, out var palette)) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var enabled = palette.Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref enabled, sizeof(int));
        // A caption painted before the attribute switch can keep a light strip around
        // the icon and title. Ask DWM to repaint the non-client frame once as well.
        _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    // Apply the dark caption before the first paint. Setting it from Loaded can leave a
    // partially painted light title bar on Windows 10.
    internal static void BindCaption(Window window) => window.SourceInitialized += (_, _) => UpdateCaption(window);

    // Owned dialogs that stay out of the taskbar use WS_EX_TOOLWINDOW, and Windows draws a
    // minimized tool window as a small floating caption. Resizable dialogs keep their
    // maximise button, but lose the minimise command that has no sensible destination.
    internal static void PrepareDialog(Window window)
    {
        BindCaption(window);
        window.SourceInitialized += (_, _) => HideMinimizeBox(window);
    }

    private static void HideMinimizeBox(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6)) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLong(hwnd, GwlStyle);
        if ((style & WsMinimizeBox) == 0) return;
        _ = SetWindowLong(hwnd, GwlStyle, style & ~WsMinimizeBox);
        var menu = GetSystemMenu(hwnd, false);
        if (menu != IntPtr.Zero) _ = DeleteMenu(menu, ScMinimize, MfByCommand);
        _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }

    private static Brush Brush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private sealed record Palette(ResourceDictionary Dictionary, bool Dark, bool HighContrast);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int length);

    private const int GwlStyle = -16;
    private const int WsMinimizeBox = 0x00020000;
    private const uint ScMinimize = 0xF020;
    private const uint MfByCommand = 0x00000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteMenu(IntPtr menu, uint position, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
