using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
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
    private readonly ShellIcons icons = new();
    private string activeSearchText = "";
    private SearchPreferences preferences = SearchPreferences.Empty;
    private SearchOptions options = new();
    private IReadOnlyList<HistoryItem> history = [];
    private readonly List<HistoryItem> sessionRecent = [];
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
    private bool parked;
    private bool desktopServicesStopped;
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
        Appearance.Apply(DisplayTheme.System);
        InitializeComponent();
        desktopIntegration = new(this, ActivateForSearch, () => RequestExit());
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
            var view = Task.Run(preferenceStore.Load);
            try
            {
                settings = await Task.Run(store.Load);
                if (closing) return;
                options = settings.Search;
                activeSearchText = SearchBox.Text;
                await engine.ApplyAsync(settings);
                ready = true;
            }
            catch (Exception ex)
            { warning = "无法加载或应用索引设置。已保留原配置，请在选项中检查。\n" + ex.Message; }
            finally { loadedConfig = true; }
            try { preferences = await view; }
            catch (Exception ex) { AddWarning("读取书签或过滤器失败：" + ex.Message); }
            if (closing) return;
            desktop = settings.Desktop ?? DesktopSettings.FromLegacy(preferences);
            // Preserve the 0.1.0 profile on disk until the user changes a setting.
            settings = settings with { Desktop = desktop };
            try { shortcuts = DesktopShortcuts.Build(desktop.Shortcuts); }
            catch (ArgumentException ex) { AddWarning("快捷键配置无效；暂使用默认按键：" + ex.Message); }
            try { using var hotkey = desktopIntegration.PrepareHotkey(shortcuts.Global); hotkey.Commit(); }
            catch (InvalidOperationException ex) { AddWarning(ex.Message); }
            AddWarning(ApplyDesktopVisuals());
            WatchSystemTheme();
            if (desktop.RecordHistory)
            {
                try { history = await Task.Run(() => preferenceStore.PruneHistory(desktop.History)); }
                catch (Exception ex) { AddWarning("读取搜索历史失败：" + ex.Message); }
            }
            if (closing) return;
            activeSearchText = SearchBox.Text;
            initialized = true;
            RebuildChoices();
            SetMenus();
            RenderStatus(engine.Status);
            await ApplyPendingLaunchAsync();
            if (closing) return;
            if (lastRequest is null && currentSearch is null) QueueSearch(immediate: true);
            if (warning is not null) Warn(warning);

            void AddWarning(string? message)
            {
                if (message is not null) warning = warning is null ? message : warning + "\n\n" + message;
            }
        }
        catch (Exception ex) { if (!closing) Warn("无法启动：" + ex.Message); }
    }

    internal void Receive(LaunchSearch request)
    {
        if (closing) return;
        ActivateForSearch();
        // A plain wake does not discard a search that arrived while starting or importing.
        if (pendingLaunch is null || request.Text is not null || request.Filter is not null || request.FileList is not null ||
            request.Filename is not null || request.Directory is not null || request.Options != new SearchOverrides()) pendingLaunch = request;
        _ = ApplyPendingLaunchAsync();
    }

    private async Task ApplyPendingLaunchAsync()
    {
        if (!initialized || closing || saving || settingsDialog is not null || fileOperation is not null || pendingLaunch is not { } launch) return;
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
            if (closing || parked) return;
            RenderStatus(status);
            settingsDialog?.SetIndexStatus(status);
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
    internal static string StageName(IndexStage stage) => stage switch
    {
        IndexStage.Waiting => "等待校准", IndexStage.Scanning => "校准中", IndexStage.Ready => "已索引 / 监听中",
        IndexStage.Stale => "待校准", IndexStage.Unavailable => "不可访问", _ => "未监听"
    };

    private SearchRequest CurrentRequest() => new(activeSearchText, options, settings.ResultLimit, sort, descending,
        (FilterBox.SelectedItem as SearchChoice)?.Category ?? SearchCategory.All, offset,
        (FilterBox.SelectedItem as SearchChoice)?.Filter, macros);

    private void QueueSearch(bool immediate = false, bool invalidate = true)
    {
        if (!initialized || !(ready || snapshot is not null) || closing || parked || saving || composing) return;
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
            var items = page.Entries.Select(e => new DisplayRow(e, icons)).ToArray();
            suppressHistory = true;
            try
            {
                ResultsGrid.ItemsSource = items;
                if (selected is not null)
                    ResultsGrid.SelectedItem = items.FirstOrDefault(i => i.Entry.FullPath.Equals(selected, StringComparison.OrdinalIgnoreCase));
                if (restoreFocusToRows && items.Length > 0) SelectFirstRow();
            }
            finally { suppressHistory = false; }
            restoreFocusToRows = false;
            lastRequest = query;
            UpdateWelcome();
            PrevButton.IsEnabled = offset > 0;
            NextButton.IsEnabled = page.HasMore && offset <= int.MaxValue - settings.ResultLimit;
            SetResult(items.Length == 0 ? $"0 项 · {page.Elapsed.TotalMilliseconds:0} ms" :
                $"第 {offset + 1L:N0}–{offset + (long)items.Length:N0} 项{(page.HasMore ? " · 还有结果" : "")} · {page.Elapsed.TotalMilliseconds:0} ms");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested || closing) { }
        catch (Exception ex)
        {
            if (closing || cancel.IsCancellationRequested) return;
            ClearResults();
            UpdateWelcome();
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
        EmptyResults.Visibility = Visibility.Collapsed;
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

    private void SetMenus()
    {
        CaseMenu.IsChecked = options.MatchCase;
        WordMenu.IsChecked = options.WholeWord;
        PathMenu.IsChecked = options.MatchPath;
        RegexMenu.IsChecked = options.Regex;
        SearchBox.ToolTip = options.Regex ? "正则模式：整个搜索框按 .NET 正则匹配" : "例如：合同 ext:pdf、*.xlsx dm:last7days、!*.tmp";
        foreach (var menu in FiltersMenu.Items.OfType<MenuItem>()) menu.IsChecked = ReferenceEquals(menu.Tag, FilterBox.SelectedItem);
        TopMenu.IsChecked = Topmost = desktop.AlwaysOnTop;
        MetadataMenu.IsChecked = desktop.ShowMetadata;
        CreatedColumn.Visibility = ExtensionColumn.Visibility = desktop.ShowMetadata ? Visibility.Visible : Visibility.Collapsed;
        RecordHistoryMenu.IsChecked = desktop.RecordHistory;
        ResultsGrid.RowHeight = desktop.CompactRows ? 25 : 32;
        SearchNowButton.Visibility = desktop.LiveSearch ? Visibility.Collapsed : Visibility.Visible;
        SetShortcutHints();
        UpdateQueryHint();
        UpdateWelcome();
        UpdateSortMark();
    }

    private void UpdateWelcome()
    {
        var welcome = snapshot is null && settings.Folders.Count == 0;
        Welcome.Visibility = welcome ? Visibility.Visible : Visibility.Collapsed;
        EmptyResults.Visibility = !welcome && lastRequest is not null && ResultsGrid.Items.Count == 0 &&
            (snapshot is not null || engine.Status.Folders.All(f => f.Stage is not (IndexStage.Waiting or IndexStage.Scanning))) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateQueryHint()
    {
        if (!desktop.LiveSearch && !string.Equals(activeSearchText, SearchBox.Text, StringComparison.Ordinal))
        { QueryHint.Text = "按 Enter 或点击“搜索”以应用输入"; return; }
        QueryHint.Text = (options.Regex ? "正则表达式" : options.MatchPath ? "匹配完整路径" : "匹配文件名") +
            (options.MatchCase ? " · 区分大小写" : " · 忽略大小写") + (options.WholeWord && !options.Regex ? " · 全词" : "");
    }

    private void SetQuery(string? text, SearchOptions flags, SearchChoice? filter = null)
    {
        composing = true;
        try
        {
            options = flags;
            if (filter is not null) FilterBox.SelectedItem = filter;
            if (text is not null) { activeSearchText = SearchBox.Text = text; SearchBox.CaretIndex = text.Length; }
            SetMenus();
        }
        finally { composing = false; }
        UpdateSearchActionIcon();
        ResetPage();
        SearchBox.Focus();
    }

    private void UpdateSearchActionIcon()
    {
        var hasText = !string.IsNullOrEmpty(SearchBox.Text);
        RecentButton.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchActionIcon();
        if (!initialized || composing) return;
        if (desktop.LiveSearch)
        {
            activeSearchText = SearchBox.Text;
            ResetPage(immediate: false);
        }
        UpdateQueryHint();
    }

    private void SearchNowClick(object sender, RoutedEventArgs e)
    {
        CommitSearch();
        SearchBox.Focus();
    }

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
        if (key == Key.Escape && (RecentPopup.IsOpen || SyntaxPopup.IsOpen))
        {
            RecentPopup.IsOpen = SyntaxPopup.IsOpen = false;
            e.Handled = true;
            return;
        }
        if ((key is Key.Escape or Key.Enter or Key.Down or Key.Up or Key.Left or Key.Right) &&
            (MainMenu.IsKeyboardFocusWithin || MainMenu.Items.OfType<MenuItem>().Any(item => item.IsSubmenuOpen))) return;
        if (shortcuts.TryGetAction(modifiers, key, out var command))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            switch (command)
            {
                case DesktopAction.FocusSearch: FocusSearchClick(sender, e); break;
                case DesktopAction.Options: OptionsClick(sender, e); break;
                case DesktopAction.AdvancedSearch: AdvancedClick(sender, e); break;
                case DesktopAction.History: HistoryClick(sender, e); break;
                case DesktopAction.Refresh: RefreshClick(sender, e); break;
            }
            return;
        }
        Action? action = (modifiers, key) switch
        {
            (ModifierKeys.Control, Key.O) => () => OpenEfuClick(sender, e),
            (ModifierKeys.Control, Key.E) => () => ExportAllClick(sender, e),
            (ModifierKeys.Control, Key.D) => () => AddBookmarkClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.F) => () => ManageFiltersClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.B) => () => ManageBookmarksClick(sender, e),
            (ModifierKeys.Control, Key.C) when ResultsGrid.IsKeyboardFocusWithin => () => CopyPathClick(sender, e),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.C) when ResultsGrid.IsKeyboardFocusWithin => () => CopyNameClick(sender, e),
            (ModifierKeys.Alt, Key.Down) when SearchBox.IsKeyboardFocusWithin => () => QuickHistoryClick(sender, e),
            (ModifierKeys.Control, Key.PageUp) when PrevButton.IsEnabled => () => TurnPage(false),
            (ModifierKeys.Control, Key.PageDown) when NextButton.IsEnabled => () => TurnPage(true),
            (ModifierKeys.Control, Key.Enter) when ResultsGrid.IsKeyboardFocusWithin => () => OpenParentClick(sender, e),
            (ModifierKeys.None, Key.Enter) when ResultsGrid.IsKeyboardFocusWithin => () => OpenClick(sender, e),
            (ModifierKeys.None, Key.Enter) when SearchBox.IsKeyboardFocusWithin => CommitSearch,
            (ModifierKeys.None, Key.Escape) when fileOperation is not null => () => fileOperation?.Cancel(),
            (ModifierKeys.None, Key.Escape) when SearchBox.Text.Length != 0 || activeSearchText.Length != 0 => () => ClearClick(sender, e),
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

    private void AppMenuClick(object sender, RoutedEventArgs e)
    {
        if (AppMenuButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = AppMenuButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void AppMenuClosed(object sender, RoutedEventArgs e)
    {
        // The icon button would otherwise keep the accent focus ring after the menu closes.
        if (!closing && IsActive && IsVisible) SearchBox.Focus();
    }

    private void WindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Popup content is logically under the window, so its preview events tunnel through
        // here too; only outside clicks should close an open popup.
        var source = e.OriginalSource as DependencyObject;
        if (RecentButton.IsMouseOver || SyntaxHelpButton.IsMouseOver ||
            IsInPopup(source, RecentPopup) || IsInPopup(source, SyntaxPopup)) return;
        ClosePopups();
    }

    private static bool IsInPopup(DependencyObject? source, Popup popup)
    {
        for (var current = source; current is not null; current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (ReferenceEquals(current, popup.Child)) return true;
        return false;
    }

    private void WindowDeactivated(object sender, EventArgs e) => ClosePopups();

    private void ClosePopups()
    {
        if (RecentPopup is null) return;
        RecentPopup.IsOpen = SyntaxPopup.IsOpen = false;
    }

    // Popups are separate top-level windows; they do not follow the owner when it moves.
    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        ClosePopups();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (IsLoaded) ClosePopups();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        UpdateMaximizeVisual();
    }

    private void UpdateMaximizeVisual()
    {
        if (MaximizeGlyph is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Text = maximized ? "" : "";
        var label = maximized ? "还原" : "最大化";
        MaximizeButton.ToolTip = label;
        AutomationProperties.SetName(MaximizeButton, label);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WindowProc);
    }

    // WindowStyle=None drops the system work-area clamp and MinWidth/MinHeight tracking on resize.
    // Keep the window inside the monitor work area and enforce MinWidth/MinHeight in physical pixels,
    // otherwise the title-bar buttons can be clipped when the window is dragged narrower than MinWidth.
    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo) return IntPtr.Zero;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return IntPtr.Zero;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var work = info.Work;
        var bounds = info.Monitor;
        mmi.MaxPosition.X = Math.Abs(work.Left - bounds.Left);
        mmi.MaxPosition.Y = Math.Abs(work.Top - bounds.Top);
        mmi.MaxSize.X = Math.Abs(work.Right - work.Left);
        mmi.MaxSize.Y = Math.Abs(work.Bottom - work.Top);
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        mmi.MinTrackSize.X = (int)Math.Ceiling(MinWidth * dpi.DpiScaleX);
        mmi.MinTrackSize.Y = (int)Math.Ceiling(MinHeight * dpi.DpiScaleY);
        mmi.MaxTrackSize.X = Math.Max(mmi.MinTrackSize.X, Math.Abs(work.Right - work.Left));
        mmi.MaxTrackSize.Y = Math.Max(mmi.MinTrackSize.Y, Math.Abs(work.Bottom - work.Top));
        Marshal.StructureToPtr(mmi, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }

    private void ExitClick(object sender, RoutedEventArgs e) => RequestExit();
    private void ClearClick(object sender, RoutedEventArgs e) => SetQuery("", options);
    private void FocusSearchClick(object sender, RoutedEventArgs e) { SearchBox.Focus(); SearchBox.SelectAll(); }

    private void SyntaxClick(object sender, RoutedEventArgs e)
    {
        if (SyntaxPopup.IsOpen) { SyntaxPopup.IsOpen = false; return; }
        RecentPopup.IsOpen = false;
        SyntaxPopup.IsOpen = true;
    }

    private void CloseSyntaxClick(object sender, RoutedEventArgs e) => SyntaxPopup.IsOpen = false;

    private void OpenHistoryOptionsClick(object sender, RoutedEventArgs e)
    {
        RecentPopup.IsOpen = false;
        ShowOptions(OptionsPage.History);
    }

    private void AboutClick(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();
    private void Warn(string message) => MessageBox.Show(this, message, "ScopeFind", MessageBoxButton.OK, MessageBoxImage.Warning);

    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || closeAllowed) return;
        e.Cancel = true;
        if (closing || !CanCloseWindow()) return;
        if (desktop.CloseToTray)
        {
            if (parked) return;
            parked = true;
            if (UpdateTrayIcon() is null && desktopIntegration.CanRestoreFromTray)
            {
                debounce.Stop();
                currentSearch?.Cancel();
                queuedRefresh = false;
                // Unwind WM_CLOSE before hiding the HWND; WPF still owns its close state here.
                _ = Dispatcher.BeginInvoke(() => { if (parked && !closing) Hide(); });
                return;
            }
            parked = false;
        }
        _ = RequestExit();
    }

    // Explicit exit does not go through the user's close-to-tray preference. A modal or
    // settings write must finish first; the management pipe reports that case as busy.
    internal bool RequestExit()
    {
        if (closing) return true;
        if (!CanCloseWindow()) return false;
        closing = true;
        _ = ShutdownWindowAsync();
        return true;
    }

    private bool CanCloseWindow() => !saving && !historyClearing && settingsDialog is null &&
        desktopIntegration.IsOwnerEnabled;

    // WPF implicitly shuts down on logoff/shutdown. Do not intercept it as a user close.
    internal void PrepareForSessionEnd()
    {
        closing = closeAllowed = true;
        StopDesktopServices();
        _ = engine.DisposeAsync();
    }

    private void StopDesktopServices()
    {
        if (desktopServicesStopped) return;
        desktopServicesStopped = true;
        debounce.Stop();
        currentSearch?.Cancel();
        fileOperation?.Cancel();
        engine.Changed -= OnIndexChanged;
        StopSystemThemeWatch();
        desktopIntegration.Dispose();
        icons.Dispose();
    }

    private async Task ShutdownWindowAsync()
    {
        await Task.Yield();
        StopDesktopServices();
        try
        {
            if (fileDone is { } done) await done.Task;
            if (snapshot is not null) await snapshot.DisposeAsync();
        }
        finally
        {
            try { await engine.DisposeAsync(); }
            finally
            {
                // A system session end may have already closed the window while we awaited cleanup.
                if (!closeAllowed) { closeAllowed = true; Close(); }
            }
        }
    }
}
