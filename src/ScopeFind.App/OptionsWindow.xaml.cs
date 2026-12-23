using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;

namespace ScopeFind.App;

internal enum OptionsPage { Appearance, Search, Shortcuts, History, Index, Folders, Exclusions }

public partial class OptionsWindow : Window
{
    private readonly ObservableCollection<FolderDraft> folders = [];
    private readonly Func<ScopeSettings, Task<string?>> apply;
    private readonly Func<bool, Task> maintainIndex;
    private readonly Func<Task> clearHistory;
    private readonly Func<IDisposable> suspendHotkey;
    private IDisposable? hotkeyCapture;
    private IndexStatus indexStatus;
    private IndexStatus? lastPresentedStatus;
    private FrameworkElement? visiblePage;
    private OptionsPage page;
    private bool rendering;
    private bool busy;
    private bool dirty;

    internal OptionsWindow(ScopeSettings settings, string databaseFile, IndexStatus status, OptionsPage initialPage,
        Func<ScopeSettings, Task<string?>> apply, Func<bool, Task> maintainIndex, Func<Task> clearHistory, Func<IDisposable> suspendHotkey)
    {
        this.apply = apply;
        this.maintainIndex = maintainIndex;
        this.clearHistory = clearHistory;
        this.suspendHotkey = suspendHotkey;
        indexStatus = status;
        InitializeComponent();
        Appearance.PrepareDialog(this);
        DatabaseBox.Text = databaseFile;
        RootsList.ItemsSource = folders;
        var desktop = settings.Desktop ?? DesktopSettings.Default;
        RenderDesktop(desktop);
        LiveToggle.IsChecked = desktop.LiveSearch;
        RenderShortcuts(desktop.Shortcuts);
        RenderHistory(desktop);
        RenderScope(settings);
        SelectPage(initialPage);
        SetFeedback("");
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) =>
        { if (e.OriginalSource is TextBox box && !box.IsReadOnly && box.GetBindingExpression(TextBox.TextProperty) is null) MarkDirty(); }));
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(CheckChanged));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(CheckChanged));
        AddHandler(Binding.SourceUpdatedEvent, new EventHandler<DataTransferEventArgs>((_, _) => MarkDirty()));
        ThemeBox.SelectionChanged += (_, _) => MarkDirty();
        foreach (var box in ShortcutBoxes())
        {
            box.PreviewKeyDown += ShortcutBoxPreviewKeyDown;
            box.GotKeyboardFocus += ShortcutBoxGotKeyboardFocus;
            box.LostKeyboardFocus += ShortcutBoxLostKeyboardFocus;
        }
    }

    private TextBox[] ShortcutBoxes() => [GlobalKeyBox, FocusKeyBox, OptionsKeyBox, AdvancedKeyBox, HistoryKeyBox, RefreshKeyBox];
    private const string ShortcutCaptureHint = "正在捕捉快捷键：按下组合键；Esc 清空，Tab 切换。";

    private void ShortcutBoxGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        hotkeyCapture ??= suspendHotkey();
        SetFeedback(ShortcutCaptureHint);
    }

    private void ShortcutBoxLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is TextBox next && ShortcutBoxes().Contains(next)) return;
        hotkeyCapture?.Dispose();
        hotkeyCapture = null;
        if (Feedback.Text == ShortcutCaptureHint) SetFeedback("");
    }

    private void ShortcutBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None) return;
        if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) return;
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        if (key == Key.Escape)
        {
            if (box.Text.Length > 0) { box.Text = string.Empty; MarkDirty(); }
            SetFeedback("已清空快捷键；应用后停用。");
            return;
        }
        var modifiers = Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0 || !ShortcutGesture.TryCapture(modifiers, key, out var gesture))
        {
            SetFeedback("请使用 Ctrl、Alt、Shift 与字母、数字、Space 或 F1–F12 的组合。");
            return;
        }
        try { _ = ShortcutGesture.Parse(gesture.ToString(), ReferenceEquals(box, GlobalKeyBox)); }
        catch (ArgumentException ex) { SetFeedback(ex.Message); return; }
        box.Text = gesture.ToString();
        MarkDirty();
        SetFeedback("");
    }

    private void SelectPage(OptionsPage selection) => Navigation.SelectedItem = Navigation.Items.OfType<ListBoxItem>()
        .First(x => string.Equals(x.Tag as string, selection.ToString(), StringComparison.Ordinal));

    private void NavigationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Navigation.SelectedItem is not ListBoxItem item || item.Tag is not string tag || !Enum.TryParse(tag, out page)) return;
        if (visiblePage is not null) visiblePage.Visibility = Visibility.Collapsed;
        (FrameworkElement View, string Title, string Description) content = page switch
        {
            OptionsPage.Appearance => (AppearancePage, "界面", "自定义主题、结果密度与窗口行为。"),
            OptionsPage.Search => (SearchPage, "搜索与结果", "设置输入行为、分页及默认匹配规则。"),
            OptionsPage.Shortcuts => (ShortcutsPage, "快捷键", "设置唤起 ScopeFind 及常用命令的按键组合。"),
            OptionsPage.History => (HistoryPage, "搜索历史", "控制是否在本机留存、留存多久，以及何时删除。"),
            OptionsPage.Index => (IndexPage, "索引状态", "查看当前生效的范围与目录状态，或执行索引维护。"),
            OptionsPage.Folders => (FoldersPage, "索引目录", "为每个根目录配置扫描深度、监听和单独的筛选规则。"),
            _ => (ExclusionsPage, "全局排除", "管理所有索引根目录共同使用的筛选规则。")
        };
        visiblePage = content.View;
        visiblePage.Visibility = Visibility.Visible;
        PageTitle.Text = content.Title;
        PageDescription.Text = content.Description;
        PageContent.ScrollToTop();
        DefaultButton.IsEnabled = !busy && page != OptionsPage.Index;
        if (page == OptionsPage.Index) RenderIndexStatus();
    }

    internal void SetIndexStatus(IndexStatus status)
    {
        indexStatus = status;
        if (page == OptionsPage.Index) RenderIndexStatus();
    }

    private void RenderIndexStatus()
    {
        var prior = lastPresentedStatus;
        if (prior is not null && prior.Error == indexStatus.Error && prior.Folders.SequenceEqual(indexStatus.Folders)) return;
        lastPresentedStatus = indexStatus;
        IndexSummary.Text = indexStatus.Error ?? (indexStatus.Folders.Count == 0 ? "当前没有生效的索引目录。" : $"{indexStatus.Folders.Count} 个生效目录");
        IndexRows.ItemsSource = indexStatus.Folders.Select(f => new StatusRow(f.Path, MainWindow.StageName(f.Stage), f.Detail ?? "—")).ToArray();
    }

    private sealed record StatusRow(string Path, string State, string Detail);

    private void RenderScope(ScopeSettings settings)
    {
        RenderFolders(settings);
        RenderExclusions(settings.Filters);
        RenderSearch(settings.Search);
        LimitBox.Text = Text(settings.ResultLimit);
    }

    private void RenderFolders(ScopeSettings settings)
    {
        folders.Clear();
        foreach (var item in settings.Folders) folders.Add(new(item));
        RootsList.SelectedIndex = folders.Count == 0 ? -1 : 0;
        UpdateEditor();
    }

    private void RenderExclusions(IndexFilters filters)
    {
        GlobalFolders.Text = filters.ExcludeFolders;
        GlobalInclude.Text = filters.IncludeFiles;
        GlobalExclude.Text = filters.ExcludeFiles;
        GlobalHidden.IsChecked = filters.ExcludeHidden;
        GlobalSystem.IsChecked = filters.ExcludeSystem;
    }

    private void RenderSearch(SearchOptions flags)
    {
        MatchCaseToggle.IsChecked = flags.MatchCase;
        MatchPathToggle.IsChecked = flags.MatchPath;
        WholeWordToggle.IsChecked = flags.WholeWord;
        RegexToggle.IsChecked = flags.Regex;
        PrecedenceToggle.IsChecked = flags.AndBeforeOr;
    }

    private void RenderDesktop(DesktopSettings desktop)
    {
        ThemeBox.SelectedIndex = (int)desktop.Theme;
        CompactToggle.IsChecked = desktop.CompactRows;
        MetadataToggle.IsChecked = desktop.ShowMetadata;
        TopToggle.IsChecked = desktop.AlwaysOnTop;
        TrayToggle.IsChecked = desktop.ShowTrayIcon;
        CloseToTrayToggle.IsChecked = desktop.CloseToTray;
    }

    private void RenderShortcuts(ShortcutSettings shortcuts)
    {
        GlobalKeyBox.Text = shortcuts.ShowWindow;
        FocusKeyBox.Text = shortcuts.FocusSearch;
        OptionsKeyBox.Text = shortcuts.Options;
        AdvancedKeyBox.Text = shortcuts.AdvancedSearch;
        HistoryKeyBox.Text = shortcuts.History;
        RefreshKeyBox.Text = shortcuts.Refresh;
    }

    private void RenderHistory(DesktopSettings desktop)
    {
        HistoryToggle.IsChecked = desktop.RecordHistory;
        DaysBox.Text = Text(desktop.History.Days);
        HistoryLimitBox.Text = Text(desktop.History.Limit);
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var chooser = new OpenFolderDialog { Title = "选择索引目录", Multiselect = true };
        if (chooser.ShowDialog(this) != true) return;
        foreach (var path in chooser.FolderNames)
        {
            var item = folders.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (item is null) { item = new(new(path)); folders.Add(item); MarkDirty(); }
            RootsList.SelectedItem = item;
            RootsList.ScrollIntoView(item);
        }
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        var draft = new FolderDraft(new(""));
        folders.Add(draft);
        MarkDirty();
        RootsList.SelectedItem = draft;
        RootsList.ScrollIntoView(draft);
        RootPathBox.Focus();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        var selected = RootsList.SelectedIndex;
        if (selected < 0) return;
        folders.RemoveAt(selected);
        MarkDirty();
        RootsList.SelectedIndex = Math.Min(selected, folders.Count - 1);
    }

    private void FolderSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateEditor();
    private void UpdateEditor()
    {
        if (Editor is not null) Editor.IsEnabled = RootsList.SelectedIndex >= 0;
        if (RemoveButton is not null) RemoveButton.IsEnabled = RootsList.SelectedIndex >= 0;
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择 Everything 配置文件", Filter = "INI 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var preview = SettingsStore.ImportEverything(picker.FileName);
            var detail = $"读取到 {preview.Settings.Folders.Count} 个目录。导入只替换草稿中的目录、排除及匹配规则；需点“应用”或“确定”才生效。";
            if (preview.Settings.Folders.Count != 0) detail += "\n\n" + string.Join("\n", preview.Settings.Folders.Take(8).Select(f => f.Path));
            if (preview.Warnings.Count != 0) detail += "\n\n" + string.Join("\n", preview.Warnings.Distinct().Take(8));
            if (MessageBox.Show(this, detail, "导入 Everything 设置", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            Edit(() => { RenderFolders(preview.Settings); RenderExclusions(preview.Settings.Filters); RenderSearch(preview.Settings.Search); });
            SelectPage(OptionsPage.Folders);
            SetFeedback("已导入草稿；尚未应用。");
        }
        catch (Exception ex) { SetFeedback("无法导入：" + ex.Message); }
    }

    private void DefaultsClick(object sender, RoutedEventArgs e)
    {
        if (page == OptionsPage.Folders && folders.Count != 0 && MessageBox.Show(this,
            "清空此页的目录草稿？点击应用或确定后，这些目录将不再参与实时索引。源文件不会被删除。",
            "恢复索引目录默认", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Edit(() =>
        {
            switch (page)
            {
                case OptionsPage.Appearance: RenderDesktop(DesktopSettings.Default); break;
                case OptionsPage.Search: RenderSearch(new()); LimitBox.Text = Text(ScopeSettings.Empty.ResultLimit); LiveToggle.IsChecked = true; break;
                case OptionsPage.Shortcuts: RenderShortcuts(ShortcutSettings.Default); break;
                case OptionsPage.History: RenderHistory(DesktopSettings.Default); break;
                case OptionsPage.Folders: RenderFolders(ScopeSettings.Empty); break;
                case OptionsPage.Exclusions: RenderExclusions(new()); break;
            }
        });
        SetFeedback("已恢复本页默认草稿；尚未应用。");
    }

    private void Edit(Action change)
    {
        rendering = true;
        try { change(); }
        finally { rendering = false; }
        MarkDirty();
    }

    private void CheckChanged(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is CheckBox box && box.GetBindingExpression(ToggleButton.IsCheckedProperty) is null) MarkDirty();
    }

    private void MarkDirty()
    {
        if (busy || rendering) return;
        dirty = true;
        ApplyButton.IsEnabled = true;
        SetFeedback("");
    }

    private ScopeSettings ReadDraft()
    {
        var global = new IndexFilters(GlobalFolders.Text, GlobalInclude.Text, GlobalExclude.Text,
            GlobalHidden.IsChecked == true, GlobalSystem.IsChecked == true);
        var search = new SearchOptions(MatchCaseToggle.IsChecked == true, MatchPathToggle.IsChecked == true,
            WholeWordToggle.IsChecked == true, RegexToggle.IsChecked == true, PrecedenceToggle.IsChecked == true);
        var shortcuts = new ShortcutSettings(GlobalKeyBox.Text.Trim(), FocusKeyBox.Text.Trim(), OptionsKeyBox.Text.Trim(),
            AdvancedKeyBox.Text.Trim(), HistoryKeyBox.Text.Trim(), RefreshKeyBox.Text.Trim());
        try { _ = DesktopShortcuts.Build(shortcuts); }
        catch (ArgumentException) { SelectPage(OptionsPage.Shortcuts); throw; }
        var desktop = new DesktopSettings
        {
            Theme = (DisplayTheme)ThemeBox.SelectedIndex, CompactRows = CompactToggle.IsChecked == true,
            AlwaysOnTop = TopToggle.IsChecked == true, ShowMetadata = MetadataToggle.IsChecked == true, ShowTrayIcon = TrayToggle.IsChecked == true,
            CloseToTray = CloseToTrayToggle.IsChecked == true, LiveSearch = LiveToggle.IsChecked == true, RecordHistory = HistoryToggle.IsChecked == true, Shortcuts = shortcuts,
            History = new(Number(DaysBox.Text, "历史保留天数", 1, 3650), Number(HistoryLimitBox.Text, "历史条数", 10, 1000))
        };
        return (new ScopeSettings(folders.Select(f => f.Build()).ToArray(), global, search, Number(LimitBox.Text, "每页结果数", 1, 5000))
            { Desktop = desktop }).Normalize();
    }

    private async void SaveClick(object sender, RoutedEventArgs e) => await ApplyAsync(close: true);
    private async void ApplyClick(object sender, RoutedEventArgs e) => await ApplyAsync(close: false);

    private async Task ApplyAsync(bool close)
    {
        if (busy) return;
        if (!dirty) { if (close) DialogResult = true; return; }
        try
        {
            var draft = ReadDraft();
            SetBusy(true);
            SetFeedback("正在应用设置…");
            var warning = await apply(draft);
            dirty = false;
            SetFeedback(warning ?? "设置已应用。之后的修改仍可取消。");
            if (close && warning is null) { SetBusy(false); DialogResult = true; }
        }
        catch (Exception ex) { SetFeedback("未能应用：" + ex.Message); }
        finally { SetBusy(false); }
    }

    private async void ReconcileClick(object sender, RoutedEventArgs e) => await MaintainAsync(false);
    private async void RebuildClick(object sender, RoutedEventArgs e)
    {
        if (busy || MessageBox.Show(this,
            "重建会清空实时索引记录，并重新扫描已应用的目录。当前不可访问目录的缓存也会移除。源文件和离线清单不受影响。继续？",
            "重建索引", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await MaintainAsync(true);
    }

    private async Task MaintainAsync(bool rebuild)
    {
        if (busy) return;
        SetBusy(true);
        SetFeedback(rebuild ? "正在提交重建…" : "正在提交校准…");
        try { await maintainIndex(rebuild); SetFeedback(rebuild ? "已清空实时索引记录，重新扫描将在后台进行。" : "已请求后台校准。可在本页跟踪目录状态。"); }
        catch (Exception ex) { SetFeedback("索引维护失败：" + ex.Message); }
        finally { SetBusy(false); }
    }

    private async void ClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (busy || MessageBox.Show(this, "永久删除当前配置的搜索历史？", "清空历史", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        SetBusy(true);
        try { await clearHistory(); SetFeedback("搜索历史已清空。此操作不需应用设置。"); }
        catch (Exception ex) { SetFeedback("无法清空搜索历史：" + ex.Message); }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Navigation.IsEnabled = PageContent.IsEnabled = ImportButton.IsEnabled = OkButton.IsEnabled = CancelButton.IsEnabled = !value;
        ApplyButton.IsEnabled = !value && dirty;
        DefaultButton.IsEnabled = !value && page != OptionsPage.Index;
    }

    private void SetFeedback(string text)
    {
        Feedback.Text = text;
        Feedback.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (busy) e.Cancel = true;
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static int Number(string text, string field, int min, int max) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max ? value :
            throw new FormatException($"{field}必须为 {min}–{max} 之间的整数。");

    public sealed class FolderDraft : INotifyPropertyChanged
    {
        private string path;

        internal FolderDraft(FolderSettings folder)
        {
            path = folder.Path;
            Monitor = folder.Monitor;
            Depth = folder.MaxDepth.ToString(CultureInfo.InvariantCulture);
            Interval = folder.RescanMinutes.ToString(CultureInfo.InvariantCulture);
            var filters = folder.Filters ?? new();
            ExcludeFolders = filters.ExcludeFolders;
            IncludeFiles = filters.IncludeFiles;
            ExcludeFiles = filters.ExcludeFiles;
            Hidden = filters.ExcludeHidden;
            SystemItems = filters.ExcludeSystem;
        }

        public string Path
        {
            get => path;
            set
            {
                if (path == value) return;
                path = value;
                PropertyChanged?.Invoke(this, new(nameof(Path)));
                PropertyChanged?.Invoke(this, new(nameof(DisplayPath)));
            }
        }
        public string DisplayPath => string.IsNullOrWhiteSpace(Path) ? "（新目录）" : Path;
        public string Depth { get; set; }
        public string Interval { get; set; }
        public bool Monitor { get; set; }
        public string ExcludeFolders { get; set; }
        public string IncludeFiles { get; set; }
        public string ExcludeFiles { get; set; }
        public bool Hidden { get; set; }
        public bool SystemItems { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal FolderSettings Build() => new(Path, Number(Depth, "最大深度", 0, 1024), Monitor, Number(Interval, "校准间隔", 0, 10_080),
            new(ExcludeFolders, IncludeFiles, ExcludeFiles, Hidden, SystemItems));
    }
}
