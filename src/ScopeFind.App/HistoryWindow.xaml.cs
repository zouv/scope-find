using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScopeFind.Core.Configuration;

namespace ScopeFind.App;

public partial class HistoryWindow : Window
{
    private readonly IReadOnlyList<HistoryItem> items;
    public string? Query { get; private set; }

    public HistoryWindow(IReadOnlyList<HistoryItem> items)
    {
        this.items = items;
        InitializeComponent();
        Appearance.PrepareDialog(this);
        Filter();
        Loaded += (_, _) => FindBox.Focus();
    }

    private void FindChanged(object sender, TextChangedEventArgs e) { if (HistoryList is not null) Filter(); }
    private void Filter()
    {
        HistoryList.ItemsSource = items.Where(i => i.Text.Contains(FindBox.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (HistoryList.Items.Count > 0) HistoryList.SelectedIndex = 0;
    }
    private void OpenClick(object sender, RoutedEventArgs e) => Open();
    private void OpenDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(HistoryList, origin) is ListBoxItem) Open();
    }
    private void Open()
    {
        if (HistoryList.SelectedItem is not HistoryItem selected) return;
        Query = selected.Text;
        DialogResult = true;
    }
}
