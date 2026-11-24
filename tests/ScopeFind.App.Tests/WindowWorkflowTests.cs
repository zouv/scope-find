using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScopeFind.Core;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.App.Tests;

public sealed class WindowWorkflowTests
{
    [Fact]
    public async Task SearchPagingPresetsOfflineIconsAndOptionApplyCancelWorkEndToEnd()
    {
        const string prefix = "scope-find-wpf-";
        var sandbox = Directory.CreateTempSubdirectory(prefix).FullName;
        var data = Path.Combine(sandbox, "data");
        var profile = Path.Combine(sandbox, "profile");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(Path.Combine(data, "excluded"));
        File.WriteAllText(Path.Combine(data, "excluded", "report 00.pdf"), "fixture");
        for (var i = 1; i <= 7; ++i) File.WriteAllText(Path.Combine(data, $"report {i:00}.pdf"), "fixture");
        File.WriteAllText(Path.Combine(data, "report receipt.txt"), "fixture");
        var listPath = Path.Combine(sandbox, "fixture.efu");
        File.WriteAllText(listPath, "Filename,Size\n" + @"\\offline.invalid\archive\archive-only.txt" + ",19\n");
        var store = new SettingsStore(profile);
        store.Save(new([new(data, Monitor: true)], new(ExcludeFolders: "excluded"), new(), 2));
        new SearchPreferencesStore(profile).Save(new([new("PDF 过滤器", "ext:pdf", "pdfs", new())],
            [new("报告", "pdfs: report", "saved_report", new(), Filter: "custom:PDF 过滤器")], ShowMetadata: true));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                MainWindow? window = null;
                var windowClosed = false;
                var app = new App(startDesktop: false);
                Exception? failed = null;
                try
                {
                    app.InitializeComponent();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    window = new MainWindow(store, LaunchSearch.Parse(["-s", "report ext:pdf"], sandbox))
                    { ShowActivated = false, ShowInTaskbar = false };
                    window.Closed += (_, _) => windowClosed = true;
                    window.Show();
                    var icon = Assert.IsAssignableFrom<BitmapFrame>(window.Icon);
                    Assert.Equal(new[] { 16, 24, 32, 48, 64, 128, 256 },
                        icon.Decoder.Frames.Select(frame => frame.PixelWidth).Order());
                    var search = (TextBox)window.FindName("SearchBox");
                    var grid = (DataGrid)window.FindName("ResultsGrid");
                    var next = (Button)window.FindName("NextButton");
                    var prev = (Button)window.FindName("PrevButton");
                    var filters = (ComboBox)window.FindName("FilterBox");
                    var bookmarks = (MenuItem)window.FindName("BookmarksMenu");
                    await Until(() => search.Text == "report ext:pdf" && next.IsEnabled && Names().SequenceEqual(["report 01.pdf", "report 02.pdf"]));
                    Assert.False(prev.IsEnabled);
                    Assert.Equal(Visibility.Visible, ((DataGridColumn)window.FindName("CreatedColumn")).Visibility);
                    Assert.True(grid.EnableRowVirtualization && grid.EnableColumnVirtualization);
                    await Until(() => IconsIn(grid).Any(x => x.EntryRow?.Name == "report 01.pdf" && HasShellImage(x)));
                    next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, next));
                    await Until(() => prev.IsEnabled && Names().SequenceEqual(["report 03.pdf", "report 04.pdf"]));
                    prev.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, prev));
                    await Until(() => Names().SequenceEqual(["report 01.pdf", "report 02.pdf"]));
                    search.Text = "receipt";
                    await Until(() => Names().SequenceEqual(["report receipt.txt"]));
                    filters.SelectedIndex = filters.Items.Count - 1;
                    await Until(() => grid.Items.Count == 0);
                    Assert.Equal("receipt", search.Text);
                    var bookmark = Assert.IsType<MenuItem>(Assert.Single(bookmarks.Items.Cast<object>()));
                    bookmark.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, bookmark));
                    await Until(() => search.Text == "pdfs: report" && Names().SequenceEqual(["report 01.pdf", "report 02.pdf"]));
                    window.Receive(LaunchSearch.Parse(["-filelist", listPath, "-s", "archive-only", "-filter", "All"], sandbox));
                    await Until(() => window.Title.Contains("fixture.efu", StringComparison.Ordinal) && Names().SequenceEqual(["archive-only.txt"]));
                    await Until(() => IconsIn(grid).Any(x => x.EntryRow?.Name == "archive-only.txt" && HasShellImage(x)));
                    var closeEfu = (MenuItem)window.FindName("CloseEfuMenu");
                    closeEfu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, closeEfu));
                    await Until(() => window.Title == "ScopeFind" && grid.Items.Count == 0);
                    Assert.False(File.Exists(Path.Combine(profile, "SearchHistory.json")));
                    Assert.Null(store.Load().Desktop);

                    await CheckMainMenuAsync(window);
                    await CheckAboutAsync(window);
                    var openOptions = (Button)window.FindName("OptionsButton");
                    var edit = dispatcher.InvokeAsync(async () =>
                    {
                        var dialog = Assert.Single(window.OwnedWindows.OfType<OptionsWindow>());
                        try
                        {
                            dialog.Width = dialog.MinWidth;
                            dialog.Height = dialog.MinHeight;
                            var apply = (Button)dialog.FindName("ApplyButton");
                            var feedback = (TextBlock)dialog.FindName("Feedback");
                            var navigation = (ListBox)dialog.FindName("Navigation");
                            var shortcuts = (TextBox)dialog.FindName("FocusKeyBox");
                            Assert.False(apply.IsEnabled);
                            Assert.Equal(7, navigation.Items.OfType<ListBoxItem>().Count(i => i.Tag is not null));
                            SelectPage("Index");
                            await Until(() => ((DataGrid)dialog.FindName("IndexRows")).Items.Count == 1);
                            Assert.False(apply.IsEnabled);
                            SelectPage("Shortcuts");
                            shortcuts.Text = "Ctrl+C";
                            Click(apply);
                            await Until(() => feedback.Text.Contains("冲突", StringComparison.Ordinal));
                            Assert.Null(store.Load().Desktop);
                            shortcuts.Text = "F6";
                            SelectPage("Appearance");
                            ((ComboBox)dialog.FindName("ThemeBox")).SelectedIndex = 2;
                            ((CheckBox)dialog.FindName("CompactToggle")).IsChecked = false;
                            ((CheckBox)dialog.FindName("CloseToTrayToggle")).IsChecked = true;
                            SelectPage("Search");
                            ((CheckBox)dialog.FindName("LiveToggle")).IsChecked = false;
                            ((TextBox)dialog.FindName("LimitBox")).Text = "3";
                            Click(apply);
                            await Until(() => feedback.Text.StartsWith("设置已应用", StringComparison.Ordinal) && !apply.IsEnabled);
                            Assert.Equal(32, grid.RowHeight);
                            Assert.Equal("F6", ((MenuItem)window.FindName("FocusSearchMenu")).InputGestureText);
                            Assert.Equal(DisplayTheme.Dark, store.Load().Desktop!.Theme);
                            if (!SystemParameters.HighContrast)
                                Assert.Equal(Color.FromRgb(0x15, 0x1C, 0x26), ((SolidColorBrush)window.Background).Color);
                            var live = (CheckBox)dialog.FindName("LiveToggle");
                            AssertContrast(live);
                            var darkStyle = live.Style;
                            Appearance.Apply(DisplayTheme.Light);
                            dialog.UpdateLayout();
                            AssertContrast(live);
                            if (!SystemParameters.HighContrast) Assert.NotSame(darkStyle, live.Style);
                            Appearance.Apply(DisplayTheme.Dark);
                            SelectPage("Folders");
                            var depth = (TextBox)dialog.FindName("DepthBox");
                            await Until(() => depth.Text == "0");
                            depth.Text = "1";
                            await Until(() => apply.IsEnabled);
                            SelectPage("History");
                            ((CheckBox)dialog.FindName("HistoryToggle")).IsChecked = true;
                            Click((Button)dialog.FindName("CancelButton"));

                            void SelectPage(string name) => navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(i => (string?)i.Tag == name);
                        }
                        finally { if (dialog.IsLoaded) dialog.Close(); }
                    }, DispatcherPriority.Background);
                    Click(openOptions);
                    await await edit.Task;
                    var current = store.Load();
                    Assert.Equal(3, current.ResultLimit);
                    Assert.Equal(0, Assert.Single(current.Folders).MaxDepth);
                    Assert.False(current.Desktop!.RecordHistory || current.Desktop.LiveSearch);
                    Assert.True(current.Desktop.ShowMetadata);
                    Assert.True(current.Desktop.CloseToTray);
                    Assert.False(current.Desktop.ShowTrayIcon); // Resident mode must supply its own tray icon.
                    search.Text = "receipt";
                    var manual = (Button)window.FindName("SearchNowButton");
                    Assert.Equal(Visibility.Visible, manual.Visibility);
                    await Task.Delay(250);
                    Assert.Empty(Names());
                    Click(manual);
                    await Until(() => Names().SequenceEqual(["report receipt.txt"]));
                    Assert.False(File.Exists(Path.Combine(profile, "SearchHistory.json")));

                    var terminated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    window.Closed += (_, _) => terminated.TrySetResult();
                    if (DesktopIntegration.HasNotificationArea)
                    {
                        window.Close();
                        await Until(() => !window.IsVisible || terminated.Task.IsCompleted);
                        Assert.Equal(Visibility.Hidden, window.Visibility);
                        Assert.False(terminated.Task.IsCompleted);
                        window.Close();
                        Assert.False(terminated.Task.IsCompleted);
                        File.WriteAllText(Path.Combine(data, "receipt while parked.txt"), "fixture");
                        await Task.Delay(600);
                        Assert.Equal(new[] { "report receipt.txt" }, Names()); // Do not rebuild the hidden result grid.
                        window.Receive(LaunchSearch.Parse([], sandbox));
                        Assert.True(window.IsVisible);
                        Assert.Equal("receipt", search.Text);
                        await Until(() => Names().Contains("receipt while parked.txt"));

                        window.Receive(LaunchSearch.Parse(["-filelist", listPath, "-s", "archive-only"], sandbox));
                        await Until(() => Names().SequenceEqual(["archive-only.txt"]));
                        window.Close();
                        window.Receive(LaunchSearch.Parse([], sandbox));
                        await Until(() => window.IsVisible && Names().SequenceEqual(["archive-only.txt"]));
                        Assert.Contains("fixture.efu", window.Title, StringComparison.Ordinal);
                        var exit = (MenuItem)window.FindName("ExitMenu");
                        exit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, exit));
                    }
                    else window.Close(); // No notification area: do not hide a window the user cannot restore from the tray.
                    await terminated.Task.WaitAsync(TimeSpan.FromSeconds(5));

                    string[] Names() => grid.Items.Cast<DisplayRow>().Select(r => r.Name).ToArray();
                }
                catch (Exception ex) { failed = ex; }
                finally
                {
                    try
                    {
                        if (window is not null && !windowClosed)
                        {
                            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            window.Closed += (_, _) => closed.TrySetResult();
                            Assert.True(window.RequestExit());
                            await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
                        }
                        app.Shutdown();
                    }
                    catch (Exception ex) { failed ??= ex; }
                    if (failed is null) done.TrySetResult();
                    else done.TrySetException(failed);
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await done.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
        finally
        {
            var leaf = Path.GetRelativePath(Path.GetTempPath(), Path.GetFullPath(sandbox));
            if (!leaf.StartsWith(prefix, StringComparison.Ordinal) || leaf.Contains(Path.DirectorySeparatorChar))
                throw new InvalidOperationException("Invalid WPF test fixture path.");
            try { Directory.Delete(sandbox, recursive: true); }
            catch (IOException) when (done.Task.IsFaulted) { /* Preserve the original WPF assertion on cleanup failure. */ }
        }
    }

    private static async Task CheckMainMenuAsync(MainWindow window)
    {
        var menu = (Menu)window.FindName("MainMenu");
        Assert.InRange(menu.ActualHeight, 24, 34);
        var search = menu.Items.OfType<MenuItem>().Single(i => ((string)i.Header).Contains("(_S)", StringComparison.Ordinal));
        var nested = (MenuItem)window.FindName("FiltersMenu");
        for (var i = 0; i < 3; i++)
        {
            search.IsSubmenuOpen = true;
            var popup = PopupFor(search);
            await Until(() => popup.IsOpen && popup.Child?.IsVisible == true);
            Assert.Equal(1d, popup.Child.Opacity);
            Assert.False(popup.AllowsTransparency);
            Assert.Equal(PopupAnimation.None, popup.PopupAnimation);
            Assert.Equal(PlacementMode.Bottom, popup.Placement);
            nested.IsSubmenuOpen = true;
            var subPopup = PopupFor(nested);
            await Until(() => subPopup.IsOpen && subPopup.Child?.IsVisible == true);
            Assert.Equal(1d, subPopup.Child.Opacity);
            Assert.Equal(PlacementMode.Right, subPopup.Placement);
            nested.IsSubmenuOpen = false;
            search.IsSubmenuOpen = false;
            await Until(() => !popup.IsOpen && !subPopup.IsOpen);
        }
        static Popup PopupFor(MenuItem item)
        {
            item.ApplyTemplate();
            return Assert.IsType<Popup>(item.Template.FindName("PART_Popup", item));
        }
    }

    private static async Task CheckAboutAsync(MainWindow window)
    {
        var check = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Assert.Single(window.OwnedWindows.OfType<AboutWindow>());
            try
            {
                Assert.Same(window, dialog.Owner);
                Assert.True(dialog.IsVisible);
                Assert.False(window.RequestExit());
                var productIcon = Assert.IsAssignableFrom<BitmapSource>(((Image)dialog.FindName("ProductIcon")).Source);
                Assert.True(productIcon.PixelWidth >= 56);
                Assert.Equal(AppInfo.Name, ((TextBlock)dialog.FindName("ProductName")).Text);
                Assert.Contains(AppInfo.Version, ((TextBlock)dialog.FindName("ProductVersion")).Text, StringComparison.Ordinal);
                var close = (Button)dialog.FindName("CloseButton");
                Assert.True(close.IsCancel && close.IsDefault);
                Click(close);
            }
            finally { if (dialog.IsLoaded) dialog.Close(); }
        }, DispatcherPriority.Background);
        var about = (MenuItem)window.FindName("AboutMenu");
        about.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, about));
        await check.Task;
    }

    private static void AssertContrast(CheckBox check)
    {
        check.UpdateLayout();
        DependencyObject? parent = check;
        while (parent is not null && parent is not Border { Background: SolidColorBrush })
            parent = VisualTreeHelper.GetParent(parent);
        var panel = Assert.IsType<Border>(parent);
        var background = Assert.IsType<SolidColorBrush>(panel.Background);
        var title = Descendants(check).First(x => x switch
        {
            AccessText label => label.Text == (string)check.Content,
            TextBlock label => label.Text == (string)check.Content,
            _ => false
        });
        var ink = Assert.IsType<SolidColorBrush>(title.GetValue(TextElement.ForegroundProperty));
        var fg = Luminance(ink.Color);
        var bg = Luminance(background.Color);
        Assert.True((Math.Max(fg, bg) + 0.05) / (Math.Min(fg, bg) + 0.05) >= 4.5, $"Insufficient contrast: {ink.Color} on {background.Color}");

        static double Channel(byte x)
        {
            var v = x / 255d;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static System.Collections.Generic.IEnumerable<ResultIcon> IconsIn(DependencyObject root)
    {
        if (root is ResultIcon icon) yield return icon;
        else for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in IconsIn(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static bool HasShellImage(ResultIcon icon) => icon.Children.OfType<Image>().Any(image => image.Source is BitmapSource { IsFrozen: true });

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        while (!condition()) await Task.Delay(30, timeout.Token);
    }
}
