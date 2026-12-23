using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace ScopeFind.App;

// Owned by the main window/dispatcher. No timers, and no tray or hotkey registration by default.
internal sealed class DesktopIntegration : IDisposable
{
    private const int FirstHotkeyId = 0x5301;
    private const int SecondHotkeyId = 0x5302;
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private readonly Window owner;
    private readonly Action activate;
    private readonly Action exit;
    private HwndSource? source;
    private int activeId;
    private ShortcutGesture? activeKey;
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? trayMenu;
    private System.Drawing.Icon? trayIcon;

    internal DesktopIntegration(Window owner, Action activate, Action exit) => (this.owner, this.activate, this.exit) = (owner, activate, exit);

    internal static bool HasNotificationArea => FindWindow("Shell_TrayWnd", null) != IntPtr.Zero;
    internal bool CanRestoreFromTray => tray?.Visible == true && HasNotificationArea;
    internal bool IsOwnerEnabled
    {
        get
        {
            var hwnd = new WindowInteropHelper(owner).Handle;
            return hwnd == IntPtr.Zero || IsWindowEnabled(hwnd);
        }
    }

    private int suspendDepth;
    private int suspendedId;

    // Suspend the active global hotkey while a shortcut field is capturing keys,
    // so pressing the current combination does not activate the main window.
    internal IDisposable SuspendHotkey()
    {
        if (suspendDepth++ == 0 && activeId != 0)
        {
            Unregister(activeId);
            suspendedId = activeId;
        }
        return new SuspendScope(this);
    }

    private void ResumeHotkey()
    {
        if (--suspendDepth > 0) return;
        suspendDepth = 0;
        var id = suspendedId;
        suspendedId = 0;
        if (id != 0 && id == activeId && activeKey is { } key && source is { IsDisposed: false })
            _ = RegisterHotKey(source.Handle, id, ModNoRepeat | (uint)key.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key.Key));
    }

    private sealed class SuspendScope(DesktopIntegration owner) : IDisposable
    {
        private bool disposed;
        public void Dispose() { if (disposed) return; disposed = true; owner.ResumeHotkey(); }
    }

    internal HotkeyChange PrepareHotkey(ShortcutGesture? next)
    {
        if (next == activeKey) return new(this, 0, next, unchanged: true);
        if (next is not { } key) return new(this, 0, null);
        if (source is null)
        {
            source = HwndSource.FromHwnd(new WindowInteropHelper(owner).EnsureHandle()) ?? throw new InvalidOperationException("主窗口尚未就绪。");
            source.AddHook(HandleMessage);
        }
        var id = activeId == FirstHotkeyId ? SecondHotkeyId : FirstHotkeyId;
        // Win32 uses Alt=1, Ctrl=2, Shift=4, the same bits as WPF ModifierKeys.
        if (!RegisterHotKey(source.Handle, id, ModNoRepeat | (uint)key.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key.Key)))
            throw new InvalidOperationException($"Windows 无法注册全局快捷键 {key}，可能已被系统或其他应用占用。", new Win32Exception());
        return new(this, id, next);
    }

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && activeId != 0 && wParam.ToInt64() == activeId)
        {
            handled = true;
            _ = owner.Dispatcher.BeginInvoke(activate);
        }
        return IntPtr.Zero;
    }

    internal void SetTrayVisible(bool visible)
    {
        if (!visible) { RemoveTray(); return; }
        if (tray is not null) return;
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/ScopeFind;component/Assets/ScopeFind.ico"));
            using var stream = resource.Stream;
            using var original = new System.Drawing.Icon(stream, 32, 32);
            trayIcon = (System.Drawing.Icon)original.Clone();
            trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("打开 ScopeFind", null, (_, _) => _ = owner.Dispatcher.BeginInvoke(activate));
            trayMenu.Items.Add("退出 ScopeFind", null, (_, _) => _ = owner.Dispatcher.BeginInvoke(exit));
            tray = new Forms.NotifyIcon { Text = "ScopeFind", Icon = trayIcon, ContextMenuStrip = trayMenu };
            tray.DoubleClick += (_, _) => _ = owner.Dispatcher.BeginInvoke(activate);
            tray.Visible = true;
        }
        catch { RemoveTray(); throw; }
    }

    private void RemoveTray()
    {
        tray?.Dispose();
        trayMenu?.Dispose();
        trayIcon?.Dispose();
        tray = null;
        trayMenu = null;
        trayIcon = null;
    }

    private void Unregister(int id)
    {
        if (id != 0 && source is { IsDisposed: false }) _ = UnregisterHotKey(source.Handle, id);
    }

    public void Dispose()
    {
        Unregister(activeId);
        activeId = 0;
        activeKey = null;
        if (source is { IsDisposed: false }) source.RemoveHook(HandleMessage);
        source = null;
        RemoveTray();
    }

    internal sealed class HotkeyChange(DesktopIntegration owner, int id, ShortcutGesture? target, bool unchanged = false) : IDisposable
    {
        private bool finished;
        internal void Commit()
        {
            if (finished) return;
            finished = true;
            if (unchanged) return;
            owner.Unregister(owner.activeId);
            owner.activeId = id;
            owner.activeKey = target;
        }
        public void Dispose()
        {
            if (finished) return;
            finished = true;
            owner.Unregister(id);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
