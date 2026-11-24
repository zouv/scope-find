using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ScopeFind.Core.Search;

namespace ScopeFind.App;

public partial class MainWindow
{
    private FileListSnapshot? snapshot;
    private CancellationTokenSource? fileOperation;
    private TaskCompletionSource? fileDone;
    private string? fileStatus;

    private async void OpenEfuClick(object sender, RoutedEventArgs e)
    {
        if (!CanStartFileOperation()) return;
        var picker = new OpenFileDialog { Title = "打开 Everything EFU 文件列表", Filter = "Everything 文件列表 (*.efu)|*.efu|所有文件 (*.*)|*.*" };
        if (picker.ShowDialog(this) == true) await OpenSnapshotAsync(picker.FileName);
    }

    private async Task<bool> OpenSnapshotAsync(string path)
    {
        if (!CanStartFileOperation()) return false;
        using var cancel = BeginFileOperation("正在读取离线清单…");
        try
        {
            var result = await FileListSnapshot.OpenAsync(path, cancel.Token);
            if (closing) { await result.DisposeAsync(); return false; }
            currentSearch?.Cancel();
            ClearResults();
            var old = snapshot;
            snapshot = result;
            RenderSource();
            if (old is not null) await old.DisposeAsync();
            EndFileOperation();
            ResetPage();
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { EndFileOperation(); SetResult("读取已取消"); return false; }
        catch (Exception ex) { EndFileOperation(); if (!closing) { SetResult("无法打开 EFU", ex.Message); Warn("无法打开 EFU：" + ex.Message); } return false; }
        finally { EndFileOperation(); }
    }

    private async void CloseEfuClick(object sender, RoutedEventArgs e)
    {
        if (closing || fileOperation is not null || snapshot is not { } old) return;
        snapshot = null;
        currentSearch?.Cancel();
        ClearResults();
        RenderSource();
        await old.DisposeAsync();
        if (closing) return;
        ResetPage();
        if (!ready) SetResult("实时索引未就绪");
    }

    private void RenderSource()
    {
        OfflineBanner.Visibility = snapshot is null ? Visibility.Collapsed : Visibility.Visible;
        SourceLabel.Text = snapshot is null ? "实时索引" : "只读离线清单";
        CloseEfuMenu.IsEnabled = snapshot is not null;
        if (snapshot is { } list)
        {
            Title = "ScopeFind — " + Path.GetFileName(list.FileName) + "（离线）";
            EfuText.Text = $"离线清单：{Path.GetFileName(list.FileName)} · 读取 {list.RowsRead:N0} 条{(list.Skipped == 0 ? "" : $" · 跳过 {list.Skipped:N0} 条")}";
            EfuText.ToolTip = "只读清单。不会打开清单里的文件，不会将其加入实时索引。";
        }
        else Title = "ScopeFind";
        RenderStatus(engine.Status);
        UpdateWelcome();
    }

    private void FileDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = CanStartFileOperation() && DroppedEfu(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void FileDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (CanStartFileOperation() && DroppedEfu(e) is { } path) await OpenSnapshotAsync(path);
    }

    private static string? DroppedEfu(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths &&
        string.Equals(Path.GetExtension(paths[0]), ".efu", StringComparison.OrdinalIgnoreCase) ? paths[0] : null;

    private async void ExportAllClick(object sender, RoutedEventArgs e) => await ExportAsync(false);
    private async void ExportSelectedClick(object sender, RoutedEventArgs e) => await ExportAsync(true);

    private async Task ExportAsync(bool selected)
    {
        if (!CanStartFileOperation() || !(ready || snapshot is not null)) return;
        var selection = selected && lastRequest is not null ? ResultsGrid.SelectedItems.OfType<DisplayRow>().Select(r => r.Entry).ToArray() : [];
        if (selected && selection.Length == 0) { Warn("请从当前结果中选中至少一项。"); return; }
        var request = CurrentRequest();
        var active = snapshot;
        try { SearchSyntax.Validate(request); }
        catch (QuerySyntaxException ex) { Warn(ex.Message); return; }
        var picker = new SaveFileDialog { Title = selected ? "导出选中项" : "导出当前查询全部（不限于当前页）",
            Filter = "Everything 文件列表 (*.efu)|*.efu|CSV 表格 (*.csv)|*.csv", FileName = "ScopeFind-results", AddExtension = true, OverwritePrompt = true };
        if (picker.ShowDialog(this) != true || !CanStartFileOperation() || !ReferenceEquals(active, snapshot)) return;
        var format = Path.GetExtension(picker.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase) || picker.FilterIndex == 2 ? ResultFormat.Csv : ResultFormat.Efu;
        using var cancel = BeginFileOperation("正在导出查询结果…");
        try
        {
            var relative = Path.GetRelativePath(store.ProfileDirectory, picker.FileName);
            var outsideProfile = Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            if (!outsideProfile || string.Equals(active?.FileName, Path.GetFullPath(picker.FileName), StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能覆盖当前离线源文件或把导出结果写到程序配置目录。");
            var count = selected ? await Task.Run(() => ResultFiles.WriteSelection(picker.FileName, format, selection, cancel.Token), cancel.Token) :
                active is null ? await engine.ExportAsync(request, picker.FileName, format, cancel.Token) :
                await active.ExportAsync(request, picker.FileName, format, cancel.Token);
            EndFileOperation();
            if (!closing) SetResult($"已导出 {count:N0} 项", picker.FileName);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        { EndFileOperation(); if (!closing) SetResult("导出已取消，原文件不变"); }
        catch (Exception ex) { if (!closing) Warn("无法导出：" + ex.Message); }
        finally { EndFileOperation(); }
    }

    private async void CountClick(object sender, RoutedEventArgs e)
    {
        if (!CanStartFileOperation() || !(ready || snapshot is not null)) return;
        var request = CurrentRequest();
        using var cancel = BeginFileOperation("正在统计匹配总数…");
        try
        {
            var count = await (snapshot is { } list ? list.CountAsync(request, cancel.Token) : engine.CountAsync(request, cancel.Token));
            EndFileOperation();
            if (!closing && request == CurrentRequest()) SetResult($"共匹配 {count:N0} 项", "统计时刻的结果；尊重 count: 上限");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        { EndFileOperation(); if (!closing) SetResult("统计已取消"); }
        catch (Exception ex) { EndFileOperation(); if (!closing) SetResult("无法统计：" + ex.Message); }
        finally { EndFileOperation(); }
    }

    private bool CanStartFileOperation() => initialized && !saving && !closing && fileOperation is null;
    private CancellationTokenSource BeginFileOperation(string status)
    {
        fileDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fileOperation = new();
        fileStatus = status;
        CancelFileButton.Visibility = Visibility.Visible;
        ResultText.Text = status;
        ResultText.ToolTip = null;
        return fileOperation;
    }

    private void EndFileOperation()
    {
        if (fileOperation is null) return;
        if (ResultText.Text == fileStatus) ResultText.Text = "";
        fileStatus = null;
        fileOperation = null;
        CancelFileButton.Visibility = Visibility.Collapsed;
        fileDone?.TrySetResult();
        fileDone = null;
        if (!closing && pendingLaunch is not null)
            _ = Dispatcher.BeginInvoke(new Action(() => _ = ApplyPendingLaunchAsync()), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void SetResult(string text, string? detail = null)
    {
        if (fileStatus is not null) return;
        ResultText.Text = text;
        ResultText.ToolTip = detail;
    }

    private void CancelFileClick(object sender, RoutedEventArgs e) => fileOperation?.Cancel();

    private void SelectOnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element && ItemsControl.ContainerFromElement(ResultsGrid, element) is DataGridRow row && !row.IsSelected)
            ResultsGrid.SelectedItem = row.Item;
    }

    private void RowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (lastRequest is not null && e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(ResultsGrid, element) is DataGridRow row && row.Item is DisplayRow item)
            _ = OpenAsync(item, false);
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    { if (lastRequest is not null && ResultsGrid.SelectedItem is DisplayRow item) _ = OpenAsync(item, false); }
    private void OpenParentClick(object sender, RoutedEventArgs e)
    { if (lastRequest is not null && ResultsGrid.SelectedItem is DisplayRow item) _ = OpenAsync(item, true); }

    private void RevealClick(object sender, RoutedEventArgs e)
    { if (lastRequest is not null && ResultsGrid.SelectedItem is DisplayRow item) _ = OpenAsync(item, false, reveal: true); }

    private async Task OpenAsync(DisplayRow item, bool parent, bool reveal = false)
    {
        if (snapshot is not null) { Warn("当前是离线清单，只能搜索、复制或导出清单记录，不会访问这些路径。"); return; }
        RememberSearch();
        var path = parent ? item.Entry.Parent : item.Entry.FullPath;
        try
        {
            await Task.Run(() =>
            {
                // Ancestors may have changed since indexing (an excluded junction could otherwise bypass the scope).
                for (string? check = path; check is not null; check = Path.GetDirectoryName(check))
                {
                    if (check.StartsWith(@"\\", StringComparison.Ordinal) && Path.GetDirectoryName(check) is null) continue;
                    if ((File.GetAttributes(check) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("该路径或其祖先已变为重解析点，请先校准索引。");
                }
                var start = reveal
                    ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                        { Arguments = "/select,\"" + path + "\"", UseShellExecute = false }
                    : new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" };
                using var process = Process.Start(start);
            });
        }
        catch (Exception ex) { if (!closing) Warn("无法打开，文件可能已移动或离线。\n" + ex.Message); }
    }

    private void CopyPathClick(object sender, RoutedEventArgs e) => CopyRows(false);
    private void CopyNameClick(object sender, RoutedEventArgs e) => CopyRows(true);
    private void CopyRows(bool nameOnly)
    {
        if (lastRequest is null) return;
        var values = ResultsGrid.SelectedItems.OfType<DisplayRow>().Select(r => nameOnly ? r.Name : r.Entry.FullPath).ToArray();
        if (values.Length == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, values)); RememberSearch(); }
        catch (Exception ex) { Warn("无法写入剪贴板：" + ex.Message); }
    }

    private void SearchFolderClick(object sender, RoutedEventArgs e)
    {
        if (lastRequest is null || ResultsGrid.SelectedItem is not DisplayRow row) return;
        var path = row.Entry.IsDirectory ? row.Entry.FullPath : row.Entry.Parent;
        var text = "under:" + SearchSyntax.Quote(path);
        if (text.Length > SearchSyntax.MaxQueryLength) { Warn("目录路径太长，无法生成查询。"); return; }
        SetQuery(text, options with { Regex = false }, choices[0]);
    }
}
