using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class MainWindow
{
    private bool suppressHistory;

    private void RebuildChoices()
    {
        var key = (FilterBox.SelectedItem as SearchChoice)?.Key;
        choices = SearchChoice.Build(preferences);
        macros = preferences.BuildMacros();
        var selected = SearchChoice.Find(choices, key) ?? choices[0];
        composing = true;
        try { FilterBox.ItemsSource = choices; FilterBox.SelectedItem = selected; }
        finally { composing = false; }
        FiltersMenu.Items.Clear();
        foreach (var choice in choices)
        {
            var menu = new MenuItem { Header = EscapeMenu(choice.Label), Tag = choice, IsCheckable = true, IsChecked = choice == selected };
            menu.Click += (_, _) => SetQuery(null, options, choice);
            FiltersMenu.Items.Add(menu);
        }
        BookmarksMenu.Items.Clear();
        foreach (var bookmark in preferences.Bookmarks)
        {
            var menu = new MenuItem { Header = EscapeMenu(bookmark.Name) };
            menu.Click += (_, _) => OpenBookmark(bookmark);
            BookmarksMenu.Items.Add(menu);
        }
        BookmarksMenu.IsEnabled = preferences.Bookmarks.Count > 0;
    }

    private static string EscapeMenu(string text) => text.Replace("_", "__");

    private void OpenBookmark(SearchBookmark bookmark)
    {
        sort = bookmark.Sort;
        descending = bookmark.Descending;
        SetQuery(bookmark.Text, bookmark.Options.Apply(options), SearchChoice.Find(choices, bookmark.Filter) ?? choices[0]);
    }

    private void AdvancedClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || saving || closing) return;
        var dialog = new AdvancedSearchWindow(options, macros) { Owner = this };
        if (dialog.ShowDialog() == true) SetQuery(dialog.Query, options with { Regex = false });
    }
    private void ManageFiltersClick(object sender, RoutedEventArgs e) => ManagePresets(false, false);
    private void AddFilterClick(object sender, RoutedEventArgs e) => ManagePresets(false, true);
    private void ManageBookmarksClick(object sender, RoutedEventArgs e) => ManagePresets(true, false);
    private void AddBookmarkClick(object sender, RoutedEventArgs e) => ManagePresets(true, true);

    private void ManagePresets(bool bookmarks, bool addCurrent)
    {
        if (!initialized || saving || closing) return;
        var current = new SearchBookmark("", addCurrent ? SearchBox.Text : "", "", addCurrent ? SearchOverrides.Capture(options) : new(),
            sort, descending, (FilterBox.SelectedItem as SearchChoice)?.Key ?? "builtin:All");
        var window = new PresetsWindow(preferences, bookmarks, current, addCurrent) { Owner = this };
        if (window.ShowDialog() == true && SavePreferences(window.Result!))
        {
            RebuildChoices();
            ResetPage();
        }
    }

    private bool SavePreferences(SearchPreferences next)
    {
        try { preferenceStore.Save(next); preferences = next; SetMenus(); return true; }
        catch (Exception ex) { SetMenus(); Warn("无法保存搜索预设：" + ex.Message); return false; }
    }

    private async void DisplayOptionsClick(object sender, RoutedEventArgs e) => await SaveFromMenuAsync(settings with
    { Desktop = desktop with { AlwaysOnTop = TopMenu.IsChecked, ShowMetadata = MetadataMenu.IsChecked } });

    private async void ToggleHistoryClick(object sender, RoutedEventArgs e) => await SaveFromMenuAsync(settings with
    { Desktop = desktop with { RecordHistory = RecordHistoryMenu.IsChecked } });

    private void CommitSearch()
    {
        var changed = !string.Equals(activeSearchText, SearchBox.Text, StringComparison.Ordinal);
        activeSearchText = SearchBox.Text;
        UpdateQueryHint();
        if (changed) ResetPage();
        else if (lastRequest is not { } request || request != CurrentRequest()) QueueSearch(immediate: true);
    }

    // Live search rarely ends with Enter. Selecting a result is the point where the
    // query proved useful, so that is when the session/history entry is recorded.
    private void ResultsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressHistory || ResultsGrid.SelectedItems.Count == 0) return;
        RememberSearch();
    }

    private void RememberSession(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        sessionRecent.RemoveAll(item => string.Equals(item.Text, text, StringComparison.Ordinal));
        sessionRecent.Insert(0, new HistoryItem(text, DateTime.UtcNow));
        if (sessionRecent.Count > 20) sessionRecent.RemoveRange(20, sessionRecent.Count - 20);
    }

    private void RememberSearch()
    {
        if (historyClearing || saving || lastRequest is not { } query) return;
        RememberSession(query.Text);
        if (!desktop.RecordHistory) return;
        try
        {
            if (history.Count > 0 && history[0].Text == query.Text && DateTime.UtcNow - history[0].UsedUtc < TimeSpan.FromMinutes(1)) return;
            history = preferenceStore.Remember(history, query.Text, desktop.History);
        }
        catch (Exception ex) { SetResult("未能保存此条历史", ex.Message); }
    }

    private void HistoryClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing) return;
        RecentPopup.IsOpen = false;
        if (!desktop.RecordHistory) { Warn("搜索历史当前已关闭，可在“历史”菜单中启用。"); return; }
        // Opened from a Popup button, showing the modal dialog synchronously while the
        // popup window is being torn down can swallow the click; defer to the next frame.
        Dispatcher.BeginInvoke(() =>
        {
            if (closing) return;
            var window = new HistoryWindow(history) { Owner = this };
            if (window.ShowDialog() == true) SetQuery(window.Query, options);
        }, System.Windows.Threading.DispatcherPriority.Normal);
    }

    private void QuickHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing) return;
        if (RecentPopup.IsOpen) { RecentPopup.IsOpen = false; return; }
        SyntaxPopup.IsOpen = false;
        BuildRecentChoices();
        RecentPopup.IsOpen = true;
    }

    private void BuildRecentChoices()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var choices = new List<RecentChoice>();
        if (desktop.RecordHistory)
            foreach (var item in history)
                if (seen.Add(item.Text)) choices.Add(new(item.Text, RelativeWhen(item.UsedUtc)));
        foreach (var item in sessionRecent)
            if (seen.Add(item.Text)) choices.Add(new(item.Text, RelativeWhen(item.UsedUtc)));
        choices = choices.Take(12).ToList();
        RecentList.ItemsSource = choices;
        var empty = choices.Count == 0;
        RecentEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        RecentEmpty.Text = desktop.RecordHistory ? "还没有最近搜索。选择搜索结果后会出现在这里。" : "本次会话还没有选择过搜索结果。";
        RecentHistoryOff.Visibility = desktop.RecordHistory ? Visibility.Collapsed : Visibility.Visible;
        RecentSeparator.Visibility = RecentHistoryAll.Visibility =
            desktop.RecordHistory && !empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string RelativeWhen(DateTime usedUtc)
    {
        var utc = usedUtc.Kind == DateTimeKind.Utc ? usedUtc : usedUtc.ToUniversalTime();
        var span = DateTime.UtcNow - utc;
        if (span < TimeSpan.FromMinutes(1)) return "刚刚";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} 分钟前";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} 小时前";
        if (span < TimeSpan.FromDays(30)) return $"{(int)span.TotalDays} 天前";
        return utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture);
    }

    private void RecentItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecentChoice choice }) return;
        RecentPopup.IsOpen = false;
        SetQuery(choice.Text, options);
        SearchBox.Focus();
    }

    private async void ClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing || saving || MessageBox.Show(this, "删除本机保存的 ScopeFind 搜索历史？不会改变书签、过滤器或索引。",
            "清空搜索历史", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { await ClearStoredHistoryAsync(); }
        catch (Exception ex) { Warn("无法清空历史：" + ex.Message); }
    }
}
