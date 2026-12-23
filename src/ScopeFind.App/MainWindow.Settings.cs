using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using ScopeFind.Core.Configuration;

namespace ScopeFind.App;

public partial class MainWindow
{
    private readonly DesktopIntegration desktopIntegration;
    private DesktopSettings desktop = DesktopSettings.Default;
    private DesktopShortcuts shortcuts = DesktopShortcuts.Build(ShortcutSettings.Default);
    private OptionsWindow? settingsDialog;
    private bool watchingTheme;
    private bool historyClearing;
    private bool maintaining;

    private void OptionsClick(object sender, RoutedEventArgs e) => ShowOptions(OptionsPage.Appearance);
    private void FolderOptionsClick(object sender, RoutedEventArgs e) => ShowOptions(OptionsPage.Folders);
    private void ShowStatusClick(object sender, RoutedEventArgs e) => ShowOptions(OptionsPage.Index);

    private void ShowOptions(OptionsPage page)
    {
        if (!CanChangeSettings() || settingsDialog is not null || maintaining) return;
        var dialog = new OptionsWindow(settings, store.DatabaseFile, engine.Status, page,
            draft => ApplySettingsAsync(draft, validateShortcuts: true), MaintainIndexAsync, ClearStoredHistoryAsync,
            () => desktopIntegration.SuspendHotkey()) { Owner = this };
        settingsDialog = dialog;
        try { _ = dialog.ShowDialog(); }
        finally
        {
            settingsDialog = null;
            if (!closing) { SearchBox.Focus(); _ = ApplyPendingLaunchAsync(); }
        }
    }

    private bool CanChangeSettings() => loadedConfig && initialized && !closing && !saving && !historyClearing && fileOperation is null;

    private async void SearchOptionsClick(object sender, RoutedEventArgs e)
    {
        var flags = options with { MatchCase = CaseMenu.IsChecked, WholeWord = WordMenu.IsChecked,
            MatchPath = PathMenu.IsChecked, Regex = RegexMenu.IsChecked };
        await SaveFromMenuAsync(settings with { Search = flags }, adoptSearchOptions: true);
    }

    private async Task SaveFromMenuAsync(ScopeSettings next, bool adoptSearchOptions = false)
    {
        if (!CanChangeSettings() || settingsDialog is not null) { SetMenus(); return; }
        try
        {
            var warning = await ApplySettingsAsync(next, adoptSearchOptions: adoptSearchOptions);
            if (warning is not null && !closing) Warn(warning);
        }
        catch (Exception ex) { if (!closing) Warn("无法应用设置：" + ex.Message); }
        finally { if (!closing) SetMenus(); }
    }

    private async Task<string?> ApplySettingsAsync(ScopeSettings draft, bool validateShortcuts = false, bool adoptSearchOptions = false)
    {
        if (!CanChangeSettings()) throw new InvalidOperationException("当前忙，请稍后重试。");
        var next = draft.Normalize();
        var nextDesktop = next.Desktop ?? desktop;
        var prior = desktop;
        var rebuildScope = !ready || settings.Filters != next.Filters || !settings.Folders.SequenceEqual(next.Folders);
        var changeFlags = (adoptSearchOptions || settings.Search != next.Search) && options != next.Search;
        var newQuery = changeFlags || settings.ResultLimit != next.ResultLimit || rebuildScope && snapshot is null;
        var validateKeys = validateShortcuts || nextDesktop.Shortcuts != prior.Shortcuts;
        var nextKeys = validateKeys ? DesktopShortcuts.Build(nextDesktop.Shortcuts) : shortcuts;
        using var hotkey = validateKeys ? desktopIntegration.PrepareHotkey(nextKeys.Global) : null;
        var resumeSearch = debounce.IsEnabled || currentSearch is not null || lastRequest is null;
        saving = true;
        debounce.Stop();
        currentSearch?.Cancel();
        string? warning = null;
        try
        {
            await Task.Run(() => store.Save(next));
            settings = next;
            desktop = nextDesktop;
            shortcuts = nextKeys;
            hotkey?.Commit();
            if (changeFlags) options = next.Search;
            if (desktop.LiveSearch && !string.Equals(activeSearchText, SearchBox.Text, StringComparison.Ordinal))
            { activeSearchText = SearchBox.Text; newQuery = true; }
            var visualWarning = ApplyDesktopVisuals();
            if (visualWarning is not null) AddWarning(visualWarning);
            if (rebuildScope)
            {
                if (snapshot is null) { ClearResults(); SetResult("正在应用索引范围…"); }
                try { await engine.ApplyAsync(next); ready = true; }
                catch (Exception ex)
                {
                    ready = false;
                    if (snapshot is null) SetResult("索引范围尚未应用", ex.Message);
                    AddWarning("设置已保存，但索引范围未能应用：" + ex.Message);
                }
            }
            if (prior.RecordHistory != desktop.RecordHistory || prior.History != desktop.History)
            {
                history = [];
                try
                {
                    var updated = prior.History != desktop.History
                        ? await Task.Run(() => preferenceStore.PruneHistory(nextDesktop.History))
                        : desktop.RecordHistory ? await Task.Run(() => preferenceStore.PruneHistory(nextDesktop.History)) : [];
                    if (desktop.RecordHistory) history = updated;
                }
                catch (Exception ex) { AddWarning("设置已保存，但未能更新历史：" + ex.Message); }
            }
            return warning;
        }
        finally
        {
            saving = false;
            if (!closing)
            {
                SetMenus();
                RenderStatus(engine.Status);
                if (newQuery) ResetPage();
                else if (resumeSearch || queuedRefresh) QueueSearch(immediate: true, invalidate: false);
                _ = ApplyPendingLaunchAsync();
            }
        }

        void AddWarning(string message) => warning = warning is null ? message : warning + "\n" + message;
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (!ready || !CanChangeSettings() || maintaining) return;
        try { await MaintainIndexAsync(false); }
        catch (Exception ex) { if (!closing) Warn("无法校准索引：" + ex.Message); }
    }

    private async Task MaintainIndexAsync(bool rebuild)
    {
        if (!ready || !CanChangeSettings() || maintaining) throw new InvalidOperationException("实时索引尚未就绪或正在处理其他操作。");
        if (settings.Folders.Count == 0) throw new InvalidOperationException("还没有生效的索引目录，请先添加目录并应用设置。");
        var pauseResults = rebuild && snapshot is null;
        maintaining = true;
        if (pauseResults)
        {
            saving = true;
            debounce.Stop();
            currentSearch?.Cancel();
            ClearResults();
            SetResult("正在重建索引…");
        }
        try
        {
            if (rebuild) await engine.RebuildAsync();
            else await engine.RefreshAsync();
        }
        finally
        {
            maintaining = false;
            if (pauseResults)
            {
                saving = false;
                if (!closing) ResetPage();
            }
            if (!closing) _ = ApplyPendingLaunchAsync();
        }
    }

    private async Task ClearStoredHistoryAsync()
    {
        if (historyClearing || saving || closing) throw new InvalidOperationException("当前忙，请稍后重试。");
        historyClearing = true;
        try { await Task.Run(preferenceStore.ClearHistory); history = []; sessionRecent.Clear(); }
        finally { historyClearing = false; }
    }

    private void SetShortcutHints()
    {
        Set(FocusSearchMenu, DesktopAction.FocusSearch);
        Set(AdvancedMenu, DesktopAction.AdvancedSearch);
        Set(HistoryMenu, DesktopAction.History);
        Set(RefreshMenu, DesktopAction.Refresh);
        if (AppMenuButton.ContextMenu?.Items.Count > 0 && AppMenuButton.ContextMenu.Items[0] is MenuItem options)
            options.InputGestureText = shortcuts.Label(DesktopAction.Options);
        void Set(MenuItem item, DesktopAction action) => item.InputGestureText = shortcuts.Label(action);
    }

    private void ActivateForSearch()
    {
        if (closing) return;
        if (OwnedWindows.OfType<Window>().LastOrDefault(window => window.IsVisible) is { } dialog)
        { _ = dialog.Activate(); return; }
        var wasParked = parked;
        if (wasParked)
        {
            parked = false;
            Show();
            _ = UpdateTrayIcon();
            RenderStatus(engine.Status);
            QueueSearch(invalidate: false);
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _ = Activate();
        SearchBox.Focus();
    }

    private string? ApplyDesktopVisuals()
    {
        Appearance.Apply(desktop.Theme);
        return UpdateTrayIcon();
    }

    private string? UpdateTrayIcon()
    {
        try { desktopIntegration.SetTrayVisible(desktop.ShowTrayIcon || parked); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException or Win32Exception or System.Runtime.InteropServices.ExternalException)
        { return "无法显示通知区域图标：" + ex.Message; }
        return null;
    }

    private void WatchSystemTheme()
    {
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        watchingTheme = true;
    }

    private void StopSystemThemeWatch()
    {
        if (!watchingTheme) return;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        watchingTheme = false;
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(SystemParameters.HighContrast)) QueueThemeUpdate(); }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or
            UserPreferenceCategory.Accessibility or UserPreferenceCategory.Desktop) QueueThemeUpdate();
    }

    private void QueueThemeUpdate()
    {
        if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(DispatcherPriority.Background,
            () => { if (!closing) Appearance.Apply(desktop.Theme); });
    }
}
