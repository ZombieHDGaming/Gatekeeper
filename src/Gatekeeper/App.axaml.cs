using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Gatekeeper;

/// <summary>Shows the main window, or only the problem that stopped the app from starting.</summary>
public partial class App(Gate? gate, string? problem) : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = problem == null ? new MainWindow { DataContext = new MainViewModel(gate!) } : new Window
            {
                Title = "Gatekeeper", Width = 480, Height = 160, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new TextBlock { Text = problem, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new(24), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            };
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
