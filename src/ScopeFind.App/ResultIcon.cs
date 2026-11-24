using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ScopeFind.App;

// Only realized cells request icons. The version protects against recycled rows and slow Shell extensions.
public sealed class ResultIcon : Grid
{
    public static readonly DependencyProperty EntryRowProperty = DependencyProperty.Register(nameof(EntryRow), typeof(DisplayRow), typeof(ResultIcon),
        new FrameworkPropertyMetadata(null, (d, _) => ((ResultIcon)d).LoadIcon()));

    private readonly TextBlock fallback = new()
    {
        FontFamily = new("Segoe MDL2 Assets"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Image image = new() { Width = 16, Height = 16, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    private int version;

    public DisplayRow? EntryRow { get => (DisplayRow?)GetValue(EntryRowProperty); set => SetValue(EntryRowProperty, value); }

    public ResultIcon()
    {
        Width = Height = 18;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        Children.Add(fallback);
        Children.Add(image);
        Loaded += (_, _) => LoadIcon();
        Unloaded += (_, _) => ++version;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        LoadIcon();
    }

    private async void LoadIcon()
    {
        var stamp = ++version;
        image.Source = null;
        image.Visibility = Visibility.Collapsed;
        fallback.Visibility = Visibility.Visible;
        fallback.Text = EntryRow?.Entry.IsDirectory == true ? "\uE8B7" : "\uE7C3";
        fallback.SetResourceReference(TextBlock.ForegroundProperty, EntryRow?.Entry.IsDirectory == true ? "SfAccent" : "SfMuted");
        if (!IsLoaded || EntryRow is not { Icons: { } icons } row) return;
        var icon = await icons.GetAsync(ShellIconKey.For(row.Entry, VisualTreeHelper.GetDpi(this).DpiScaleX >= 1.5));
        if (stamp != version || icon is null || !IsLoaded) return;
        image.Source = icon;
        image.Visibility = Visibility.Visible;
        fallback.Visibility = Visibility.Collapsed;
    }
}
