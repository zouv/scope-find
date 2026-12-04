using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class PresetsWindow : Window
{
    private readonly SearchPreferences prior;
    private readonly bool bookmarks;
    private readonly SearchBookmark current;
    private readonly ObservableCollection<Draft> drafts = [];
    public SearchPreferences? Result { get; private set; }

    public PresetsWindow(SearchPreferences preferences, bool bookmarks, SearchBookmark current, bool addCurrent)
    {
        prior = preferences;
        this.bookmarks = bookmarks;
        this.current = current;
        InitializeComponent();
        Appearance.PrepareDialog(this);
        Title = bookmarks ? "组织书签" : "组织搜索过滤器";
        Hint.Text = bookmarks ? "打开书签会恢复搜索词、匹配选项、过滤器和排序；不会修改索引范围。" :
            "过滤器与搜索框中的查询同时生效，不会修改搜索文字或索引规则。";
        BookmarkFields.Visibility = bookmarks ? Visibility.Visible : Visibility.Collapsed;
        ItemsBox.ItemsSource = drafts;
        if (bookmarks)
        {
            SavedFilterBox.ItemsSource = SearchChoice.Build(preferences);
            SortBox.ItemsSource = new[] { new SortChoice(SearchSort.Name, "名称"), new SortChoice(SearchSort.ParentPath, "路径"),
                new SortChoice(SearchSort.Size, "大小"), new SortChoice(SearchSort.Modified, "修改时间"),
                new SortChoice(SearchSort.Created, "创建时间"), new SortChoice(SearchSort.Extension, "类型") };
        }
        Render(preferences, addCurrent ? -1 : 0);
        if (addCurrent) Loaded += (_, _) => Add();
    }

    private void Render(SearchPreferences values, int selection)
    {
        drafts.Clear();
        var choices = SearchChoice.Build(values);
        if (bookmarks)
            foreach (var b in values.Bookmarks) drafts.Add(new(b with { Filter = (SearchChoice.Find(choices, b.Filter) ?? choices[0]).Key }));
        else
            foreach (var f in values.Filters) drafts.Add(new(new(f.Name, f.Text, f.Macro, f.Options)));
        ItemsBox.SelectedIndex = selection >= 0 && drafts.Count > 0 ? Math.Min(drafts.Count - 1, selection) : -1;
        UpdateSelection();
    }

    private void AddClick(object sender, RoutedEventArgs e) => Add();
    private void Add()
    {
        var label = bookmarks ? "新建书签" : "新建过滤器";
        var name = label;
        for (var i = 2; drafts.Any(d => d.Name.Trim() == name); ++i) name = label + " " + i;
        var entry = new Draft(current with { Name = name });
        drafts.Add(entry);
        ItemsBox.SelectedItem = entry;
        ItemsBox.ScrollIntoView(entry);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        var i = ItemsBox.SelectedIndex;
        if (i < 0) return;
        drafts.RemoveAt(i);
        ItemsBox.SelectedIndex = Math.Min(i, drafts.Count - 1);
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void UpdateSelection()
    {
        if (Editor is not null) Editor.IsEnabled = ItemsBox.SelectedIndex >= 0;
        if (RemoveButton is not null) RemoveButton.IsEnabled = ItemsBox.SelectedIndex >= 0;
    }

    private SearchPreferences Build() => (bookmarks ? prior with { Bookmarks = drafts.Select(d => d.ToBookmark()).ToArray() } :
        prior with { Filters = drafts.Select(d => new SearchFilter(d.Name.Trim(), d.Text, d.Macro.Trim(), d.Options)).ToArray() }).Validate();

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        try { Result = Build(); DialogResult = true; }
        catch (Exception ex) { Warn(ex.Message); }
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = bookmarks ? "选择 Bookmarks.csv" : "选择 Filters.csv", Filter = "CSV (*.csv)|*.csv|所有文件 (*.*)|*.*" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var preview = EverythingPresets.Import(picker.FileName, Build(), bookmarks);
            var note = $"可合并 {preview.Added} 项，跳过 {preview.Skipped} 项。不覆盖同名项；点击“确定”才会写入 ScopeFind。";
            if (preview.Warnings.Count != 0) note += "\n\n" + string.Join('\n', preview.Warnings.Take(8));
            if (MessageBox.Show(this, note, Title, MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK)
                Render(preview.Preferences, ItemsBox.SelectedIndex);
        }
        catch (Exception ex) { Warn("无法导入：" + ex.Message); }
    }

    private void Warn(string message) => MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    private sealed record SortChoice(SearchSort Key, string Label);

    public sealed class Draft(SearchBookmark item) : INotifyPropertyChanged
    {
        private string name = item.Name;
        public string Name
        {
            get => name;
            set { if (value == name) return; name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
        }
        public string Text { get; set; } = item.Text;
        public string Macro { get; set; } = item.Macro;
        public string? Filter { get; set; } = item.Filter;
        public bool? MatchCase { get; set; } = item.Options.MatchCase;
        public bool? MatchPath { get; set; } = item.Options.MatchPath;
        public bool? WholeWord { get; set; } = item.Options.WholeWord;
        public bool? Regex { get; set; } = item.Options.Regex;
        public SearchSort Sort { get; set; } = item.Sort;
        public bool Descending { get; set; } = item.Descending;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal SearchOverrides Options => new(MatchCase, MatchPath, WholeWord, Regex);
        internal SearchBookmark ToBookmark() => new(Name.Trim(), Text, Macro.Trim(), Options, Sort, Descending, Filter ?? "");
    }
}
