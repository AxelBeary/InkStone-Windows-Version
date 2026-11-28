using InkStone.App.Native;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;

namespace InkStone.App.Views;

public sealed partial class ReferenceImageWindow : Window
{
    private bool _closed;

    public ReferenceImageWindow(Window owner, ElementTheme theme)
    {
        InitializeComponent();
        Root.RequestedTheme = theme;
        Title = "参考图 — 砚绘 InkStone";
        SwapChainPanelInterop.ApplyAppIcon(AppWindow);
        double dpi = SwapChainPanelInterop.GetWindowDpiScale(owner);
        var area = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(area.Width, (int)Math.Round(440 * dpi));
        int height = Math.Min(area.Height, (int)Math.Round(400 * dpi));
        int x = Math.Clamp(owner.AppWindow.Position.X + owner.AppWindow.Size.Width - width,
            area.X, area.X + area.Width - width);
        int y = Math.Clamp(owner.AppWindow.Position.Y + (int)Math.Round(64 * dpi),
            area.Y, area.Y + area.Height - height);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        Closed += (_, _) => _closed = true;
    }

    internal void UpdateTheme(ElementTheme theme) => Root.RequestedTheme = theme;

    private async void Choose_Click(object sender, RoutedEventArgs e)
    {
        ChooseButton.IsEnabled = false;
        try
        {
            var file = await RasterImagePicker.PickAsync(this);
            if (file == null || _closed) return;
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var image = new BitmapImage();
            // Limit the longest dimension while preserving the aspect ratio of tall references.
            const int limit = 2560;
            if (decoder.OrientedPixelWidth >= decoder.OrientedPixelHeight && decoder.OrientedPixelWidth > limit)
                image.DecodePixelWidth = limit;
            else if (decoder.OrientedPixelHeight > limit)
                image.DecodePixelHeight = limit;
            stream.Seek(0);
            await image.SetSourceAsync(stream);
            if (_closed) return;
            Preview.Source = image;
            Title = $"{file.Name} — 参考图";
            Message.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (_closed) return;
            Message.Text = $"无法打开参考图：{ex.Message}";
            Message.Visibility = Visibility.Visible;
        }
        finally
        {
            if (!_closed) ChooseButton.IsEnabled = true;
        }
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = PinButton.IsChecked == true;
    }
}
