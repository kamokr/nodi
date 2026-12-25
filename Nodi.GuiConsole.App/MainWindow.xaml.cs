using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Nodi.GuiConsole.App;

/// <summary>The window of the console: a title bar with the menu and the session's state, and the views of one session.</summary>
public sealed partial class MainWindow : Window
{
    private readonly ConsoleSession _session = new();

    /// <summary>Creates the window, with a session that is signed out.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Title = Strings.Title;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Resize(new SizeInt32(1280, 800));

        var settings = AppSettings.Load();
        _session.Address = Uri.TryCreate(settings.Address, UriKind.Absolute, out var address) ? address : null;
        _session.Login = settings.Login;
        SignInPanel.Session = _session;
        ConsolePanel.Session = _session;
        ConsolePanel.RegisterPropertyChangedCallback(ConsoleView.FilterProperty, (_, _) => ShowFilter());
        _session.PropertyChanged += OnSessionChanged;
        ShowState();
        Closed += (_, _) => _ = _session.DisposeAsync();

        AppTitleBar.Loaded += (_, _) => SetTitleBarRegions();
        AppTitleBar.SizeChanged += (_, _) => SetTitleBarRegions();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ConsoleSession.State))
            return;
        ShowState();
        if (_session.State == SessionState.Connected)
            new AppSettings(_session.Address?.ToString(), _session.Login).Save();
    }

    /// <summary>The sign-in view while no account is signed in, and the console otherwise.</summary>
    private void ShowState()
    {
        var state = _session.State;
        var signedIn = state is SessionState.Connected or SessionState.Reconnecting;
        SignInPage.Visibility = SignInPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        Navigation.Visibility = ConsolePanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        SignOutItem.IsEnabled = signedIn;
        AccountButton.IsEnabled = signedIn;
        AccountItem.Text = _session.Login ?? "";
        Title = signedIn && _session.Address is { } address ? $"{Strings.Title} – {address.Authority}" : Strings.Title;
        StateText.Text = state switch
        {
            SessionState.SigningIn => Strings.SigningIn,
            SessionState.Connected => Strings.Connected,
            SessionState.Reconnecting => Strings.Reconnecting,
            _ => Strings.SignedOut,
        };
        StateDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[state switch
        {
            SessionState.Connected => "SystemFillColorSuccessBrush",
            SessionState.Reconnecting or SessionState.SigningIn => "SystemFillColorCautionBrush",
            _ => "SystemFillColorNeutralBrush",
        }];
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item)
            return;
        ConsolePanel.Filter = item == RolesItem ? TreeFilter.Roles : item == AccountsItem ? TreeFilter.Accounts : TreeFilter.Nodes;
    }

    /// <summary>The item of the console's filter is selected, also when the console changes it itself.</summary>
    private void ShowFilter() => Navigation.SelectedItem = ConsolePanel.Filter switch
    {
        TreeFilter.Roles => RolesItem,
        TreeFilter.Accounts => AccountsItem,
        _ => NodesItem,
    };

    /// <summary>The caption buttons keep their place, and the menu and the buttons of the title bar take clicks.</summary>
    private void SetTitleBarRegions()
    {
        if (AppTitleBar.XamlRoot is not { } root)
            return;
        var scale = root.RasterizationScale;
        CaptionButtonsColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / scale);
        RectInt32 RegionOf(FrameworkElement element)
        {
            var bounds = element.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return new RectInt32((int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale), (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
        }
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [RegionOf(Menu), RegionOf(TitleBarButtons)]);
    }

    private void OnSignOut(object sender, RoutedEventArgs e) => _ = _session.SignOutAsync();

    /// <summary>The account changes its own password with the core's action, if the console can tell that it may.</summary>
    private void OnAccountMenuOpening(object? sender, object e)
        => ChangePasswordItem.IsEnabled = _session.Connection is { } connection && ConsolePanel.MayInvoke(connection.Account, Core.ChangePassword.Name) != false;

    private void OnChangePassword(object sender, RoutedEventArgs e)
    {
        if (_session.Connection is { } connection)
            ConsolePanel.Invoke(connection.Account, Core.ChangePassword.Name);
    }

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnAlwaysOnTop(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = AlwaysOnTopItem.IsChecked;
    }

    private async void OnAbout(object sender, RoutedEventArgs e)
    {
        var version = typeof(ConsoleSession).Assembly.GetName().Version!;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = Strings.Title,
            Content = string.Format(Strings.AboutText, $"{version.Major}.{version.Minor}.{version.Build}"),
            CloseButtonText = Strings.Close,
        };
        await dialog.ShowAsync();
    }
}
