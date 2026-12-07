using Dexium.Diagnostics;
using Dexium.UI;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;

namespace Dexium;

public sealed partial class App : Application
{
    private AppController? _controller;

    public App()
    {
        RequestedTheme = ApplicationTheme.Dark;
        UnhandledException += (_, e) =>
        {
            Log.Error("App", "Unhandled exception", e.Exception);
            e.Handled = true; // keep the receiver alive; the error is in the log
        };
        Suspending += OnSuspending;
        Resuming += OnResuming;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Window.Current.Content is null)
        {
            ApplicationView.PreferredLaunchViewSize = new Size(1280, 860);
            ApplicationView.PreferredLaunchWindowingMode = ApplicationViewWindowingMode.PreferredLaunchViewSize;
            ConfigureTitleBar();

            _controller = new AppController(Window.Current.Dispatcher);
            Window.Current.Content = _controller.Root;
        }

        Window.Current.Activate();
        if (_controller is not null)
        {
            try { await _controller.InitializeAsync(); }
            catch (Exception ex) { Log.Error("App", "Initialization failed", ex); }
        }
    }

    private static void ConfigureTitleBar()
    {
        var titleBar = ApplicationView.GetForCurrentView().TitleBar;
        titleBar.BackgroundColor = Ui.Background;
        titleBar.ForegroundColor = Ui.TextPrimary;
        titleBar.InactiveBackgroundColor = Ui.Background;
        titleBar.ButtonBackgroundColor = Ui.Background;
        titleBar.ButtonForegroundColor = Ui.TextPrimary;
        titleBar.ButtonInactiveBackgroundColor = Ui.Background;
        titleBar.ButtonHoverBackgroundColor = Ui.SurfaceRaised;
        CoreApplication.GetCurrentView().TitleBar.ExtendViewIntoTitleBar = false;
    }

    private async void OnSuspending(object? sender, SuspendingEventArgs e)
    {
        var deferral = e.SuspendingOperation.GetDeferral();
        try
        {
            Log.Info("App", "Suspending");
            if (_controller is not null) await _controller.OnSuspendingAsync();
        }
        catch (Exception ex) { Log.Error("App", "Suspend cleanup failed", ex); }
        finally { deferral.Complete(); }
    }

    private async void OnResuming(object? sender, object e)
    {
        Log.Info("App", "Resuming");
        try { if (_controller is not null) await _controller.OnResumingAsync(); }
        catch (Exception ex) { Log.Error("App", "Resume failed", ex); }
    }
}
