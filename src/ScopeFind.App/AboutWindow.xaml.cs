using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using ScopeFind.Core;

namespace ScopeFind.App;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        Appearance.BindCaption(this);
        // The title bar uses the first/small frame. Use a larger frame from the same ICO here.
        ProductIcon.Source = (Icon as BitmapFrame)?.Decoder?.Frames.OrderByDescending(frame => frame.PixelWidth).FirstOrDefault() ?? Icon;
        ProductName.Text = AppInfo.Name;
        ProductVersion.Text = $"版本 {AppInfo.Version} @zouv";
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}
