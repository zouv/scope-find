using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class MainWindow
{
    private string? pendingHistory;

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
        UpdateHistoryControls();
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

    private void DisplayOptionsClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing) { SetMenus(); return; }
        SavePreferences(preferences with { AlwaysOnTop = TopMenu.IsChecked, ShowMetadata = MetadataMenu.IsChecked });
    }

    private void ToggleHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing) { SetMenus(); return; }
        if (!SavePreferences(preferences with { RecordHistory = RecordHistoryMenu.IsChecked })) return;
        try { history = preferences.RecordHistory ? preferenceStore.LoadHistory() : []; }
        catch (Exception ex) { Warn("读取搜索历史失败：" + ex.Message); }
        UpdateHistoryControls();
    }

    private void UpdateHistoryControls() => HistoryButton.IsEnabled = preferences.RecordHistory;

    private void CommitSearch()
    {
        pendingHistory = preferences.RecordHistory ? SearchBox.Text : null;
        if (lastRequest is { } request && request == CurrentRequest()) CommitPendingHistory(request);
        else QueueSearch(immediate: true);
    }

    private void CommitPendingHistory(SearchRequest request)
    {
        if (pendingHistory == request.Text) RememberSearch();
        pendingHistory = null;
    }

    private void RememberSearch()
    {
        if (!preferences.RecordHistory || lastRequest is not { } query) return;
        try
        {
            if (history.Count > 0 && history[0].Text == query.Text && DateTime.UtcNow - history[0].UsedUtc < TimeSpan.FromMinutes(1)) return;
            history = preferenceStore.Remember(history, query.Text);
        }
        catch (Exception ex) { SetResult("未能保存此条历史", ex.Message); }
    }

    private void HistoryClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing) return;
        if (!preferences.RecordHistory) { Warn("搜索历史当前已关闭，可在“历史”菜单中启用。"); return; }
        var window = new HistoryWindow(history) { Owner = this };
        if (window.ShowDialog() == true) SetQuery(window.Query, options);
    }

    private void QuickHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!preferences.RecordHistory || !initialized || closing) return;
        var menu = new ContextMenu { PlacementTarget = HistoryButton, Placement = PlacementMode.Bottom };
        foreach (var item in history.Take(12))
        {
            var entry = new MenuItem { Header = EscapeMenu(item.Text.Length > 90 ? item.Text[..90] + "…" : item.Text), ToolTip = item.Text };
            entry.Click += (_, _) => SetQuery(item.Text, options);
            menu.Items.Add(entry);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "查找全部历史…" };
        all.Click += HistoryClick;
        menu.Items.Add(all);
        menu.IsOpen = true;
    }

    private void ClearHistoryClick(object sender, RoutedEventArgs e)
    {
        if (!initialized || closing || MessageBox.Show(this, "删除本机保存的 ScopeFind 搜索历史？不会改变书签、过滤器或索引。",
            "清空搜索历史", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { preferenceStore.ClearHistory(); history = []; pendingHistory = null; }
        catch (Exception ex) { Warn("无法清空历史：" + ex.Message); }
    }
}
