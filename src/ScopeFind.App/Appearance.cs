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
    private static readonly string[] Keys = ["SfBase", "SfSurface", "SfSubtle", "SfStroke", "SfText", "SfMuted", "SfAccent", "SfAccentWash", "SfHover", "SfDisabled"];
    private static readonly uint[] Light = [0xF3F6FA, 0xFFFFFF, 0xF7F9FC, 0xD8E2EC, 0x16283C, 0x465F78, 0x096583, 0xE5F3F8, 0xEAF1F8, 0x586D82];
    private static readonly uint[] Dark = [0x151C26, 0x1C2532, 0x212D3C, 0x39495C, 0xEBF2F9, 0xB2C5D9, 0x81DEF2, 0x1D3B4B, 0x29394B, 0x889CAF];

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
                SystemColors.GrayTextBrush];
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
}
