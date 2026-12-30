using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Gatekeeper;

public partial class App(Gate gate) : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(gate) };
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Any click or key press counts as activity for the idle sign-out
        AddHandler(PointerPressedEvent, (_, _) => (DataContext as MainViewModel)?.Touch(), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, _) => (DataContext as MainViewModel)?.Touch(), RoutingStrategies.Tunnel);
    }
}
