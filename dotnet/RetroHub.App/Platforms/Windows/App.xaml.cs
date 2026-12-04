using Microsoft.UI.Xaml;

namespace RetroHub.App.WinUI;

public partial class App : MauiWinUIApplication
{
    public App()
    {
        if (!WindowsInstance.Enter()) Environment.Exit(0);
        InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
