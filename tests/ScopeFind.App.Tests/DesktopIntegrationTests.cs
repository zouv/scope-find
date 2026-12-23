using System;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.App.Tests;

public sealed class DesktopIntegrationTests
{
    [Fact]
    public void ShortcutValidationPreservesFixedEditingKeysAndRejectsLocalAndGlobalDuplicates()
    {
        var settings = ShortcutSettings.Default with { FocusSearch = "ctrl + Shift + 1", Refresh = "", ShowWindow = "Alt+Ctrl+Space" };
        var shortcuts = DesktopShortcuts.Build(settings);
        Assert.Equal("Ctrl+Alt+Space", shortcuts.Global.ToString());
        Assert.True(shortcuts.TryGetAction(ModifierKeys.Control | ModifierKeys.Shift, Key.D1, out var action));
        Assert.Equal(DesktopAction.FocusSearch, action);
        Assert.False(shortcuts.TryGetAction(ModifierKeys.Control, Key.F, out _));
        Assert.False(shortcuts.TryGetAction(ModifierKeys.None, Key.F5, out _));
        Assert.Throws<ArgumentException>(() => DesktopShortcuts.Build(settings with { Options = "Ctrl+C" }));
        Assert.Throws<ArgumentException>(() => DesktopShortcuts.Build(settings with { Options = "Shift+Ctrl+1" }));
        Assert.Throws<ArgumentException>(() => DesktopShortcuts.Build(settings with { Options = "Ctrl+Alt+Space" }));
        Assert.Throws<ArgumentException>(() => DesktopShortcuts.Build(settings with { ShowWindow = "F12" }));
        Assert.Throws<ArgumentException>(() => DesktopShortcuts.Build(settings with { ShowWindow = "Alt+F4" }));
    }

    [Fact]
    public void ShortcutCaptureFormatsSupportedCombinations()
    {
        Assert.True(ShortcutGesture.TryCapture(ModifierKeys.Control | ModifierKeys.Alt, Key.A, out var letter));
        Assert.Equal("Ctrl+Alt+A", letter.ToString());
        Assert.True(ShortcutGesture.TryCapture(ModifierKeys.Control | ModifierKeys.Shift, Key.D1, out var digit));
        Assert.Equal("Ctrl+Shift+1", digit.ToString());
        Assert.True(ShortcutGesture.TryCapture(ModifierKeys.None, Key.F5, out var function));
        Assert.Equal("F5", function.ToString());
        Assert.True(ShortcutGesture.TryCapture(ModifierKeys.Alt, Key.Space, out var space));
        Assert.Equal("Alt+Space", space.ToString());
        Assert.False(ShortcutGesture.TryCapture(ModifierKeys.Control, Key.Enter, out _));
        Assert.False(ShortcutGesture.TryCapture(ModifierKeys.Windows, Key.A, out _));
    }

    [Fact]
    public async Task ManagedExitEndpointIgnoresInvalidCommandsAndReportsBusyOrAccepted()
    {
        var name = "ScopeFind.Test.Exit." + Guid.NewGuid();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var called = 0;
        var listener = InstanceChannel.ListenForExitAsync(name,
            _ => Task.FromResult(Interlocked.Increment(ref called) > 1), timeout.Token);
        try
        {
            Assert.Equal(-1, await Send(7));
            Assert.Equal(0, await Send(1));
            Assert.Equal(1, await Send(1));
            Assert.Equal(2, called);
        }
        finally { await timeout.CancelAsync(); await listener; }

        async Task<int> Send(byte command)
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token);
            await pipe.WriteAsync(new[] { command }, timeout.Token);
            var reply = new byte[1];
            return await pipe.ReadAsync(reply, timeout.Token) == 0 ? -1 : reply[0];
        }
    }

    [Fact]
    public async Task IconsRequestSyntheticTypesOnOneStaAndShareFrozenImagesAcrossPaths()
    {
        var called = new ConcurrentQueue<(ShellIconKey Key, ApartmentState Apartment)>();
        using var icons = new ShellIcons(key =>
        {
            called.Enqueue((key, Thread.CurrentThread.GetApartmentState()));
            return BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
        });
        var pdf = ShellIconKey.For(Row("report.PDF", @"\\offline.invalid\not-opened"), false);
        var same = ShellIconKey.For(Row("another.pdf", @"C:\Fictional"), false);
        var folder = ShellIconKey.For(Row("dotted.pdf", @"\\offline.invalid\not-opened", true), false);
        var large = ShellIconKey.For(Row("another.pdf", @"C:\Fictional"), true);
        Assert.Equal("ScopeFindIconFile.pdf", pdf.ProbeName);
        Assert.Equal("ScopeFindIconFolder", folder.ProbeName);
        var first = icons.GetAsync(pdf);
        Assert.Same(first, icons.GetAsync(same));
        Assert.NotSame(first, icons.GetAsync(large));
        Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(5)))!.IsFrozen);
        Assert.True((await icons.GetAsync(folder).WaitAsync(TimeSpan.FromSeconds(5)))!.IsFrozen);
        Assert.Equal(3, called.Count);
        Assert.All(called, item => Assert.Equal(ApartmentState.STA, item.Apartment));

        static SearchEntry Row(string name, string parent, bool directory = false) => new(name, parent, null, null, directory);
    }
}
