namespace EasyNetdisk.Client;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Light;
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("Disk", (h, _) =>
        {
#if WINDOWS
            h.PlatformView.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
            h.PlatformView.Padding = new Microsoft.UI.Xaml.Thickness(3);
            h.PlatformView.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
#elif ANDROID
            h.PlatformView.Background = null;
            h.PlatformView.SetPadding(0,0,0,0);
#endif
        });
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = new MainPage();
        var window = new Window(page) { Title = "EasyNetdisk" };
#if WINDOWS
        window.Width = 1140;
        window.Height = 760;
        window.MinimumWidth = 520;
        window.MinimumHeight = 510;
        window.Created += (_, _) => Desktop.Attach(window, page);
#endif
        window.Destroying += (_, _) => page.Shutdown();
        return window;
    }
}
