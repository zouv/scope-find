using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScopeFind.Core;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class MainWindow : Window
{
    private readonly SettingsStore store;
    private readonly SearchPreferencesStore preferenceStore;
    private readonly IndexEngine engine;
    private readonly DispatcherTimer debounce;
    private ScopeSettings settings = ScopeSettings.Empty;
    private SearchPreferences preferences = SearchPreferences.Empty;
    private SearchOptions options = new();
    private IReadOnlyList<HistoryItem> history = [];
    private IReadOnlyDictionary<string, SearchMacro> macros = new Dictionary<string, SearchMacro>();
    private IReadOnlyList<SearchChoice> choices = [];
    private SearchRequest? lastRequest;
    private CancellationTokenSource? currentSearch;
    private LaunchSearch? pendingLaunch;
    private bool loadedConfig;
    private bool initialized;
    private bool ready;
    private bool closing;
    private bool closeAllowed;
    private bool saving;
    private bool composing;
    private bool queuedRefresh;
    private bool restoreFocusToRows;
    private SearchSort sort = SearchSort.Name;
    private bool descending;
    private int offset;

    public MainWindow(SettingsStore store, LaunchSearch initial)
    {
        this.store = store;
        preferenceStore = new(store.ProfileDirectory);
        pendingLaunch = initial;
        InitializeComponent();
        NameColumn.SortDirection = ListSortDirection.Ascending;
        debounce = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(95) };
        debounce.Tick += (_, _) => { debounce.Stop(); _ = RunSearchAsync(); };
        engine = new(store.ProfileDirectory, store.DatabaseFile);
        engine.Changed += OnIndexChanged;
        Loaded += LoadAsync;
    }

    private async void LoadAsync(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadAsync;
        SearchBox.Focus();
        string? warning = null;
        try
        {
            var view = Task.Run(() =>
            {
                var pref = preferenceStore.Load();
                return (pref, pref.RecordHistory ? preferenceStore.LoadHistory() : Array.Empty<HistoryItem>());
            });
            try
            {
                settings = await Task.Run(store.Load);
                if (closing) return;
                options = settings.Search;
                await engine.ApplyAsync(settings);
                ready = true;
            }
            catch (Exception ex)
            { warning = "无法加载或应用索引设置。已保留原配置，请在选项中检查。\n" + ex.Message; }
            finally { loadedConfig = true; }
            try { (preferences, history) = await view; }
            catch (Exception ex) { warning = (warning is null ? "" : warning + "\n\n") + "读取搜索预设或历史失败：" + ex.Message; }
            if (closing) return;
            initialized = true;
            RebuildChoices();
            SetMenus();
            RenderStatus(engine.Status);
            await ApplyPendingLaunchAsync();
            if (closing) return;
            if (lastRequest is null && currentSearch is null) QueueSearch(immediate: true);
            if (warning is not null) Warn(warning);
        }
        catch (Exception ex) { if (!closing) Warn("无法启动：" + ex.Message); }
    }

    internal void Receive(LaunchSearch request)
    {
        if (closing) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _ = Activate();
        // A plain wake does not discard a search that arrived while starting or importing.
        if (pendingLaunch is null || request.Text is not null || request.Filter is not null || request.FileList is not null ||
            request.Filename is not null || request.Directory is not null || request.Options != new SearchOverrides()) pendingLaunch = request;
        _ = ApplyPendingLaunchAsync();
    }

    private async Task ApplyPendingLaunchAsync()
    {
        if (!initialized || closing || saving || fileOperation is not null || pendingLaunch is not { } launch) return;
        pendingLaunch = null;
        try
        {
            var (text, flags) = launch.Compose(options);
            var filter = launch.Filter is null ? null : SearchChoice.Find(choices, launch.Filter);
            if (launch.Filter is not null && filter is null) throw new ArgumentException("找不到指定的搜索过滤器。\n" + launch.Filter);
            if (launch.FileList is { } path && !await OpenSnapshotAsync(path)) return;
            if (closing) return;
            if (text is not null || filter is not null || options != flags) SetQuery(text, flags, filter);
            if (pendingLaunch is not null) await ApplyPendingLaunchAsync();
        }
        catch (Exception ex) { if (!closing) Warn("无法应用打开请求：" + ex.Message); }
    }

    private void OnIndexChanged(IndexStatus status)
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (closing) return;
            RenderStatus(status);
            if (snapshot is null && status.RowsChanged && !saving) QueueSearch(invalidate: false);
        });
    }

    private void RenderStatus(IndexStatus status)
    {
        if (snapshot is not null)
        {
            IndexText.Text = "当前搜索来源：只读离线清单";
            IndexText.ToolTip = "实时索引仍独立运行。关闭清单后恢复实时查询。";
            return;
        }
        if (status.Error is not null || (loadedConfig && !ready && !saving))
        {
            IndexText.Text = "实时索引未就绪";
            IndexText.ToolTip = status.Error ?? "请检查索引设置。";
            return;
        }
        var folders = status.Folders;
        var working = folders.Count(s => s.Stage is IndexStage.Waiting or IndexStage.Scanning);
        var offline = folders.Count(s => s.Stage is IndexStage.Stale or IndexStage.Unavailable);
        var unmonitored = folders.Count(s => s.Stage == IndexStage.NotMonitored);
        IndexText.Text = folders.Count == 0 ? "未配置索引目录" : working != 0 ? $"正在校准 · {working}/{folders.Count} 个目录待完成" :
            offline != 0 ? $"{offline} 个目录可能已过时" : unmonitored != 0 ? $"{folders.Count} 个目录 · {unmonitored} 个未实时监听" :
            $"{folders.Count} 个目录 · 正在监听";
        IndexText.ToolTip = StatusDetails(status);
    }

    private static string StatusDetails(IndexStatus status) => status.Error ?? (status.Folders.Count == 0 ? "尚未添加索引目录。" :
        string.Join("\n", status.Folders.Select(f => $"{f.Path}  ·  {f.Detail ?? StageName(f.Stage)}")));
    private static string StageName(IndexStage stage) => stage switch
    {
        IndexStage.Waiting => "等待校准", IndexStage.Scanning => "校准中", IndexStage.Ready => "已索引 / 监听中",
        IndexStage.Stale => "待校准", IndexStage.Unavailable => "不可访问", _ => "未监听"
    };

    private SearchRequest CurrentRequest() => new(SearchBox.Text, options, settings.ResultLimit, sort, descending,
        (FilterBox.SelectedItem as SearchChoice)?.Category ?? SearchCategory.All, offset,
        (FilterBox.SelectedItem as SearchChoice)?.Filter, macros);

    private void QueueSearch(bool immediate = false, bool invalidate = true)
    {
        if (!initialized || !(ready || snapshot is not null) || closing || saving || composing) return;
        if (!invalidate && currentSearch is not null) { queuedRefresh = true; return; }
        if (!invalidate && debounce.IsEnabled) return;
        if (invalidate)
        {
            currentSearch?.Cancel();
            lastRequest = null;
            PrevButton.IsEnabled = NextButton.IsEnabled = false;
        }
        debounce.Stop();
        if (immediate) _ = RunSearchAsync();
        else debounce.Start();
    }

    private void ResetPage(bool immediate = true)
    {
        offset = 0;
        QueueSearch(immediate);
    }

    private async Task RunSearchAsync()
    {
        currentSearch?.Cancel();
        using var cancel = new CancellationTokenSource();
        currentSearch = cancel;
        var query = CurrentRequest();
        try
        {
            var active = snapshot;
            var page = await (active is null ? engine.SearchAsync(query, cancel.Token) : active.SearchAsync(query, cancel.Token));
            if (closing || cancel.IsCancellationRequested || currentSearch != cancel || saving) return;
            if (page.Entries.Count == 0 && offset > 0)
            {
                // Live updates can remove the last page; return to the first rather than getting stuck on an empty page.
                offset = 0;
                _ = RunSearchAsync();
                return;
            }
            var selected = (ResultsGrid.SelectedItem as DisplayRow)?.Entry.FullPath;
            var items = page.Entries.Select(e => new DisplayRow(e)).ToArray();
            ResultsGrid.ItemsSource = items;
            if (selected is not null)
                ResultsGrid.SelectedItem = items.FirstOrDefault(i => i.Entry.FullPath.Equals(selected, StringComparison.OrdinalIgnoreCase));
            if (restoreFocusToRows && items.Length > 0) SelectFirstRow();
            restoreFocusToRows = false;
            lastRequest = query;
            UpdateWelcome();
            PrevButton.IsEnabled = offset > 0;
            NextButton.IsEnabled = page.HasMore && offset <= int.MaxValue - settings.ResultLimit;
            SetResult(items.Length == 0 ? $"0 项 · {page.Elapsed.TotalMilliseconds:0} ms" :
                $"第 {offset + 1L:N0}–{offset + (long)items.Length:N0} 项{(page.HasMore ? " · 还有结果" : "")} · {page.Elapsed.TotalMilliseconds:0} ms");
            CommitPendingHistory(query);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested || closing) { }
        catch (Exception ex)
        {
            if (closing || cancel.IsCancellationRequested) return;
            ClearResults();
            pendingHistory = null;
            SetResult(ex is QuerySyntaxException ? ex.Message : "无法完成搜索", ex.Message);
        }
        finally
        {
            if (currentSearch == cancel)
            {
                currentSearch = null;
                if (queuedRefresh) { queuedRefresh = false; QueueSearch(invalidate: false); }
            }
        }
    }

    private void ClearResults()
    {
        lastRequest = null;
        ResultsGrid.ItemsSource = null;
        PrevButton.IsEnabled = NextButton.IsEnabled = false;
    }

    private void PrevClick(object sender, RoutedEventArgs e) => TurnPage(false);
    private void NextClick(object sender, RoutedEventArgs e) => TurnPage(true);
    private void TurnPage(bool forward)
    {
        if (!(forward ? NextButton.IsEnabled : PrevButton.IsEnabled)) return;
        restoreFocusToRows = ResultsGrid.IsKeyboardFocusWithin;
        offset = forward ? offset + settings.ResultLimit : Math.Max(0, offset - settings.ResultLimit);
        ClearResults();
        QueueSearch(immediate: true);
    }

    private async void OptionsClick(object sender, RoutedEventArgs e)
    {
        if (saving || closing || !loadedConfig || !initialized || fileOperation is not null) return;
        var dialog = new OptionsWindow(settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        await SaveAsync(dialog.Result!, applyIndex: true);
        SearchBox.Focus();
    }

    private async void SearchOptionsClick(object sender, RoutedEventArgs e)
    {
        if (saving || !initialized || closing) { SetMenus(); return; }
        var flags = options with { MatchCase = CaseMenu.IsChecked, WholeWord = WordMenu.IsChecked,
            MatchPath = PathMenu.IsChecked, Regex = RegexMenu.IsChecked };
        await SaveAsync(settings with { Search = flags }, applyIndex: false);
    }

    private async Task SaveAsync(ScopeSettings next, bool applyIndex)
    {
        saving = true;
        debounce.Stop();
        currentSearch?.Cancel();
        if (applyIndex && snapshot is null)
        {
            ClearResults();
            SetResult("正在应用索引范围…");
        }
        var writeCompleted = false;
        try
        {
            await Task.Run(() => store.Save(next));
            if (closing) return;
            writeCompleted = true;
            settings = next;
            options = next.Search;
            if (applyIndex) { await engine.ApplyAsync(next); ready = true; }
        }
        catch (Exception ex)
        {
            if (applyIndex && writeCompleted) { ready = false; SetResult("索引范围尚未应用，请重试或重启"); }
            if (!closing) Warn("无法应用设置：" + ex.Message);
        }
        finally
        {
            saving = false;
            if (!closing)
            {
                SetMenus();
                RenderStatus(engine.Status);
                ResetPage();
                _ = ApplyPendingLaunchAsync();
            }
        }
    }

    private void SetMenus()
    {
        CaseMenu.IsChecked = options.MatchCase;
        WordMenu.IsChecked = options.WholeWord;
        PathMenu.IsChecked = options.MatchPath;
        RegexMenu.IsChecked = options.Regex;
        SearchBox.ToolTip = options.Regex ? "正则模式：整个搜索框按 .NET 正则匹配" : "例如：合同 ext:pdf、*.xlsx dm:last7days、!*.tmp";
        foreach (var menu in FiltersMenu.Items.OfType<MenuItem>()) menu.IsChecked = ReferenceEquals(menu.Tag, FilterBox.SelectedItem);
        TopMenu.IsChecked = Topmost = preferences.AlwaysOnTop;
        MetadataMenu.IsChecked = preferences.ShowMetadata;
        CreatedColumn.Visibility = ExtensionColumn.Visibility = preferences.ShowMetadata ? Visibility.Visible : Visibility.Collapsed;
        RecordHistoryMenu.IsChecked = preferences.RecordHistory;
        UpdateWelcome();
        UpdateSortMark();
    }

    private void UpdateWelcome() => Welcome.Visibility = snapshot is null && settings.Folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void SetQuery(string? text, SearchOptions flags, SearchChoice? filter = null)
    {
        composing = true;
        try
        {
            options = flags;
            if (filter is not null) FilterBox.SelectedItem = filter;
            if (text is not null) { SearchBox.Text = text; SearchBox.CaretIndex = text.Length; }
            SetMenus();
        }
        finally { composing = false; }
        ResetPage();
        SearchBox.Focus();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async Task RefreshAsync()
    {
        if (!ready || closing || saving) return;
        try { await engine.RefreshAsync(); }
        catch (Exception ex) { if (!closing) Warn("无法校准索引：" + ex.Message); }
    }

    private void SearchTextChanged(object sender, TextChangedEventArgs e) { if (initialized && !composing) ResetPage(immediate: false); }
    private void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || composing) return;
        foreach (var menu in FiltersMenu.Items.OfType<MenuItem>()) menu.IsChecked = ReferenceEquals(menu.Tag, FilterBox.SelectedItem);
        ResetPage();
    }

    private void SortResults(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (!Enum.TryParse<SearchSort>(e.Column.SortMemberPath, out var next)) return;
        descending = next == sort && !descending;
        sort = next;
        UpdateSortMark();
        ResetPage();
    }

    private void UpdateSortMark()
    {
        foreach (var column in ResultsGrid.Columns)
            column.SortDirection = string.Equals(column.SortMemberPath, sort.ToString(), StringComparison.Ordinal) ?
                (descending ? ListSortDirection.Descending : ListSortDirection.Ascending) : null;
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? action = (modifiers, key) switch
        {
            (ModifierKeys.Control, Key.F) => () => FocusSearchClick(sender, e),
            (ModifierKeys.Control, Key.P) => () => OptionsClick(sender, e),
            (ModifierKeys.Control, Key.O) => () => OpenEfuClick(sender, e),
            (ModifierKeys.Control, Key.E) => () => ExportAllClick(sender, e),
            (ModifierKeys.Control, Key.D) => () => AddBookmarkClick(sender, e),
            (ModifierKeys.Control, Key.H) => () => HistoryClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.F) => () => ManageFiltersClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.B) => () => ManageBookmarksClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.S) => () => AdvancedClick(sender, e),
            (ModifierKeys.Control, Key.C) when ResultsGrid.IsKeyboardFocusWithin => () => CopyPathClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.C) when ResultsGrid.IsKeyboardFocusWithin => () => CopyNameClick(sender, e),
            (ModifierKeys.Alt, Key.Down) when SearchBox.IsKeyboardFocusWithin => () => QuickHistoryClick(sender, e),
            (ModifierKeys.Control, Key.PageUp) when PrevButton.IsEnabled => () => TurnPage(false),
            (ModifierKeys.Control, Key.PageDown) when NextButton.IsEnabled => () => TurnPage(true),
            (ModifierKeys.Control, Key.Enter) when ResultsGrid.IsKeyboardFocusWithin => () => OpenParentClick(sender, e),
            (ModifierKeys.None, Key.Enter) when ResultsGrid.IsKeyboardFocusWithin => () => OpenClick(sender, e),
            (ModifierKeys.None, Key.Enter) when SearchBox.IsKeyboardFocusWithin => CommitSearch,
            (ModifierKeys.None, Key.F5) => () => _ = RefreshAsync(),
            (ModifierKeys.None, Key.Escape) when fileOperation is not null => () => fileOperation?.Cancel(),
            (ModifierKeys.None, Key.Escape) when SearchBox.Text.Length != 0 => () => ClearClick(sender, e),
            (ModifierKeys.None, Key.Down) when SearchBox.IsKeyboardFocusWithin && lastRequest is not null && ResultsGrid.Items.Count > 0 => SelectFirstRow,
            _ => null
        };
        if (action is null) return;
        e.Handled = true;
        action();
    }

    private void SelectFirstRow()
    {
        if (ResultsGrid.Items.Count == 0) return;
        ResultsGrid.SelectedIndex = 0;
        ResultsGrid.ScrollIntoView(ResultsGrid.Items[0]);
        ResultsGrid.Focus();
        if (ResultsGrid.ItemContainerGenerator.ContainerFromIndex(0) is DataGridRow row) row.Focus();
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void ClearClick(object sender, RoutedEventArgs e) { SearchBox.Clear(); SearchBox.Focus(); }
    private void FocusSearchClick(object sender, RoutedEventArgs e) { SearchBox.Focus(); SearchBox.SelectAll(); }
    private void ShowStatusClick(object sender, RoutedEventArgs e) => MessageBox.Show(this, StatusDetails(engine.Status), "实时索引状态", MessageBoxButton.OK);
    private void SyntaxClick(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "空格=同时满足；|=或；!=排除；< >=分组；双引号=短语；* 和 ? 默认匹配全名。\n\n" +
        "合同 ext:pdf;docx  ｜  <预算|财务> !*.tmp  ｜  size:>1gb  ｜  dm:last7days  ｜  dc:2026-11\n" +
        "parent:\"C:\\Docs\"（直接子项）、under:\"C:\\Docs\"（整棵子树）、file:、folder:、attrib:h、dupe:、sizedupe:。\n" +
        "可用 path:、case:、ww:、wfn:、regex:、startwith:、endwith:、count:。重复名称或大小不代表内容相同。\n\n" +
        "只查索引中的文件名和元数据，不读取正文。", "ScopeFind 搜索语法", MessageBoxButton.OK);
    private void AboutClick(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        $"ScopeFind {AppInfo.Version}\n仅索引已选目录。无需 Everything 或管理员权限。", "关于 ScopeFind", MessageBoxButton.OK);
    private void Warn(string message) => MessageBox.Show(this, message, "ScopeFind", MessageBoxButton.OK, MessageBoxImage.Warning);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || closeAllowed) return;
        e.Cancel = true;
        if (!closing) _ = ShutdownWindowAsync();
    }

    private async Task ShutdownWindowAsync()
    {
        closing = true;
        await Task.Yield();
        debounce.Stop();
        currentSearch?.Cancel();
        fileOperation?.Cancel();
        engine.Changed -= OnIndexChanged;
        try
        {
            if (fileDone is { } done) await done.Task;
            if (snapshot is not null) await snapshot.DisposeAsync();
            await engine.DisposeAsync();
        }
        finally { closeAllowed = true; Close(); }
    }
}
