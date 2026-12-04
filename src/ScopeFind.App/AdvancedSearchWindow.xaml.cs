using System;
using System.Collections.Generic;
using System.Windows;
using Microsoft.Win32;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class AdvancedSearchWindow : Window
{
    private readonly SearchOptions options;
    private readonly IReadOnlyDictionary<string, SearchMacro> macros;
    public string Query { get; private set; } = "";

    public AdvancedSearchWindow(SearchOptions options, IReadOnlyDictionary<string, SearchMacro> macros)
    {
        this.options = options;
        this.macros = macros;
        InitializeComponent();
        Appearance.PrepareDialog(this);
        Loaded += (_, _) => AllBox.Focus();
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择搜索范围（不会修改索引）" };
        if (picker.ShowDialog(this) == true) DirectoryBox.Text = picker.FolderName;
    }

    private void SearchClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Query = new AdvancedQuery(AllBox.Text, AnyBox.Text, PhraseBox.Text, ExcludeBox.Text,
                DirectoryBox.Text, Subfolders.IsChecked == true, ExtensionsBox.Text, (SearchCategory)CategoryBox.SelectedIndex,
                SizeBox.Text, ModifiedBox.Text, CreatedBox.Text).Compose(options, macros);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or QuerySyntaxException)
        { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
