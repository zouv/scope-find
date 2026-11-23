using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScopeFind.Core.Configuration;

namespace ScopeFind.App;

public partial class OptionsWindow : Window
{
    private readonly ObservableCollection<FolderDraft> folders = [];
    public ScopeSettings? Result { get; private set; }

    public OptionsWindow(ScopeSettings settings)
    {
        InitializeComponent();
        RootsList.ItemsSource = folders;
        Render(settings);
    }

    private void Render(ScopeSettings settings)
    {
        folders.Clear();
        foreach (var item in settings.Folders) folders.Add(new(item));
        RootsList.SelectedIndex = folders.Count == 0 ? -1 : 0;
        UpdateEditor();
        GlobalFolders.Text = settings.Filters.ExcludeFolders;
        GlobalInclude.Text = settings.Filters.IncludeFiles;
        GlobalExclude.Text = settings.Filters.ExcludeFiles;
        GlobalHidden.IsChecked = settings.Filters.ExcludeHidden;
        GlobalSystem.IsChecked = settings.Filters.ExcludeSystem;
        MatchCaseToggle.IsChecked = settings.Search.MatchCase;
        MatchPathToggle.IsChecked = settings.Search.MatchPath;
        WholeWordToggle.IsChecked = settings.Search.WholeWord;
        RegexToggle.IsChecked = settings.Search.Regex;
        PrecedenceToggle.IsChecked = settings.Search.AndBeforeOr;
        LimitBox.Text = settings.ResultLimit.ToString(CultureInfo.InvariantCulture);
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var chooser = new OpenFolderDialog { Title = "选择索引目录", Multiselect = true };
        if (chooser.ShowDialog(this) != true) return;
        foreach (var path in chooser.FolderNames)
        {
            var item = folders.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (item is null) { item = new(new(path)); folders.Add(item); }
            RootsList.SelectedItem = item;
            RootsList.ScrollIntoView(item);
        }
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        var draft = new FolderDraft(new(""));
        folders.Add(draft);
        RootsList.SelectedItem = draft;
        RootsList.ScrollIntoView(draft);
        RootPathBox.Focus();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        var selected = RootsList.SelectedIndex;
        if (selected < 0) return;
        folders.RemoveAt(selected);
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
            var dirs = preview.Settings.Folders.Select(f => f.Path).Take(8).ToArray();
            var detail = $"读取到 {preview.Settings.Folders.Count} 个目录。导入会替换此窗口的设置草稿。\n确认后仍需点击“确定”，才会应用索引。";
            if (dirs.Length != 0) detail += "\n\n" + string.Join("\n", dirs);
            if (preview.Warnings.Count != 0) detail += "\n\n" + string.Join("\n", preview.Warnings.Distinct().Take(8));
            if (MessageBox.Show(this, detail, "导入 Everything 设置", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            var limit = int.TryParse(LimitBox.Text, out var parsed) ? parsed : 200;
            Render(preview.Settings with { ResultLimit = limit });
        }
        catch (Exception ex) { MessageBox.Show(this, "无法导入：" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var global = new IndexFilters(GlobalFolders.Text, GlobalInclude.Text, GlobalExclude.Text,
                GlobalHidden.IsChecked == true, GlobalSystem.IsChecked == true);
            var search = new SearchOptions(MatchCaseToggle.IsChecked == true, MatchPathToggle.IsChecked == true,
                WholeWordToggle.IsChecked == true, RegexToggle.IsChecked == true, PrecedenceToggle.IsChecked == true);
            Result = new ScopeSettings(folders.Select(f => f.Build()).ToArray(), global, search, Number(LimitBox.Text, "结果数上限")).Normalize();
            DialogResult = true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "请检查设置", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static int Number(string text, string field) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value :
        throw new FormatException(field + "必须为整数。");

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
            set { if (path == value) return; path = value; PropertyChanged?.Invoke(this, new(nameof(Path))); }
        }
        public string Depth { get; set; }
        public string Interval { get; set; }
        public bool Monitor { get; set; }
        public string ExcludeFolders { get; set; }
        public string IncludeFiles { get; set; }
        public string ExcludeFiles { get; set; }
        public bool Hidden { get; set; }
        public bool SystemItems { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal FolderSettings Build() => new(Path, Number(Depth, "最大深度"), Monitor, Number(Interval, "校准间隔"),
            new(ExcludeFolders, IncludeFiles, ExcludeFiles, Hidden, SystemItems));
    }
}
