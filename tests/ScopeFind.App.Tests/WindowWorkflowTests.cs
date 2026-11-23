using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;
using Xunit;

namespace ScopeFind.App.Tests;

public sealed class WindowWorkflowTests
{
    [Fact]
    public async Task MainWindowSearchPagePresetThenClose()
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
        File.WriteAllText(listPath, "Filename,Size\narchive-only.txt,19\n");
        var store = new SettingsStore(profile);
        store.Save(new([new(data, Monitor: false)], new(ExcludeFolders: "excluded"), new(), 2));
        new SearchPreferencesStore(profile).Save(new([new("PDF 过滤器", "ext:pdf", "pdfs", new())],
            [new("报告", "pdfs: report", "saved_report", new(), Filter: "custom:PDF 过滤器")]));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                MainWindow? window = null;
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                Exception? failed = null;
                try
                {
                    window = new MainWindow(store, LaunchSearch.Parse(["-s", "report ext:pdf"], sandbox))
                    { ShowActivated = false, ShowInTaskbar = false };
                    window.Show();
                    var search = (TextBox)window.FindName("SearchBox");
                    var grid = (DataGrid)window.FindName("ResultsGrid");
                    var next = (Button)window.FindName("NextButton");
                    var prev = (Button)window.FindName("PrevButton");
                    var filters = (ComboBox)window.FindName("FilterBox");
                    var bookmarks = (MenuItem)window.FindName("BookmarksMenu");
                    await Until(() => search.Text == "report ext:pdf" && next.IsEnabled && Names().SequenceEqual(["report 01.pdf", "report 02.pdf"]));
                    Assert.False(prev.IsEnabled);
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
                    var closeEfu = (MenuItem)window.FindName("CloseEfuMenu");
                    closeEfu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, closeEfu));
                    await Until(() => window.Title == "ScopeFind" && grid.Items.Count == 0);
                    Assert.False(File.Exists(Path.Combine(profile, "SearchHistory.json")));

                    string[] Names() => grid.Items.Cast<DisplayRow>().Select(r => r.Name).ToArray();
                }
                catch (Exception ex) { failed = ex; }
                finally
                {
                    try
                    {
                        if (window?.IsLoaded == true)
                        {
                            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            window.Closed += (_, _) => closed.TrySetResult();
                            window.Close();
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
            Directory.Delete(sandbox, recursive: true);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        while (!condition()) await Task.Delay(30, timeout.Token);
    }
}
