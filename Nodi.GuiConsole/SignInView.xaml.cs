using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Nodi.GuiConsole;

/// <summary>Signs a session in: the server's host name or IP address and its port, a login and a password. It shows the host and port of the session's address, and its login, when it has them.</summary>
public sealed partial class SignInView : UserControl
{
    /// <summary>The session that it signs in.</summary>
    public static readonly DependencyProperty SessionProperty = DependencyProperty.Register(nameof(Session), typeof(ConsoleSession), typeof(SignInView),
        new PropertyMetadata(null, (view, e) => ((SignInView)view).OnSessionChanged((ConsoleSession?)e.OldValue, (ConsoleSession?)e.NewValue)));

    /// <summary>The icon of the application, which the view shows above its title. Null: it shows none.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(ImageSource), typeof(SignInView),
        new PropertyMetadata(null, (view, e) => ((SignInView)view).ShowIcon((ImageSource?)e.NewValue)));

    /// <summary>The port that the view shows until the session has an address: that of the example server.</summary>
    private const string DefaultPort = "5001";

    private readonly DispatcherQueueTimer _countdown;
    private string? _problem;   // what the view itself found wrong with what was typed, or why the application provided no server
    private bool _choosing;     // while the application provides the server

    /// <summary>Creates the view.</summary>
    public SignInView()
    {
        InitializeComponent();
        PortBox.Text = DefaultPort;
        _countdown = DispatcherQueue.CreateTimer();
        _countdown.Interval = TimeSpan.FromSeconds(1);
        _countdown.Tick += (_, _) => ShowProblem();
        Loaded += (_, _) => FocusFirstEmpty();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Visible)
                FocusFirstEmpty();
        });
    }

    /// <summary>The session that it signs in.</summary>
    public ConsoleSession? Session
    {
        get => (ConsoleSession?)GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    /// <summary>The icon of the application, which the view shows above its title. Null: it shows none.</summary>
    public ImageSource? Icon
    {
        get => (ImageSource?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>
    /// Provides the server to sign in to at the address that the user typed, such as one with a <see cref="NodiServer.CertificateValidation"/>
    /// that accepts a self-signed certificate. The view calls it on the UI thread, before it sends the login and the password, and is busy
    /// until it returns, so the application can read the server's certificate and ask the user about it. Null: the view signs in to a
    /// <see cref="NodiServer"/> with the address alone, whose certificate the operating system validates.
    /// </summary>
    /// <remarks>
    /// If it returns no server, the view sends nothing, and shows the problem that it returns, if any. If the user has declined, there
    /// is no problem to show. If it throws, the view shows what went wrong.
    /// </remarks>
    public Func<Uri, Task<(NodiServer? Server, string? Problem)>>? ServerFor { get; set; }

    private void ShowIcon(ImageSource? icon)
    {
        IconImage.Source = icon;
        IconImage.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSessionChanged(ConsoleSession? old, ConsoleSession? session)
    {
        if (old is not null)
            old.PropertyChanged -= OnSessionPropertyChanged;
        if (session is not null)
            session.PropertyChanged += OnSessionPropertyChanged;
        ShowAddressAndLogin();
        ShowState();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ConsoleSession.State):
                ShowState();
                break;
            case nameof(ConsoleSession.Message) or nameof(ConsoleSession.RetryAt):
                ShowProblem();
                break;
            case nameof(ConsoleSession.Address) or nameof(ConsoleSession.Login):
                ShowAddressAndLogin();
                break;
        }
    }

    private void ShowAddressAndLogin()
    {
        if (Session?.Address is { } address)
            (HostBox.Text, PortBox.Text) = ConsoleSession.FieldsOf(address);
        if (Session?.Login is { } login)
            LoginBox.Text = login;
    }

    private void ShowState()
    {
        var busy = _choosing || Session?.State == SessionState.SigningIn;
        HostBox.IsEnabled = PortBox.IsEnabled = LoginBox.IsEnabled = PasswordBox.IsEnabled = !busy;
        Busy.IsActive = busy;
        SignInText.Opacity = busy ? 0 : 1;
        ShowProblem();
    }

    /// <summary>What was wrong with the last attempt, and when the server accepts another one, if it refuses them for a while.</summary>
    private void ShowProblem()
    {
        var text = _problem ?? Session?.Message;
        var wait = Session?.RetryAt is { } at ? at - Session.Time.GetUtcNow() : TimeSpan.Zero;
        if (wait > TimeSpan.Zero)
        {
            text = $"{text} {string.Format(Strings.TryAgainIn, Math.Ceiling(wait.TotalSeconds))}".Trim();
            _countdown.Start();
        }
        else
            _countdown.Stop();
        ProblemBar.Message = text ?? "";
        ProblemBar.IsOpen = text is not null;
        SignInButton.IsEnabled = !_choosing && Session?.State == SessionState.SignedOut && wait <= TimeSpan.Zero;
    }

    private void FocusFirstEmpty()
    {
        var empty = HostBox.Text.Length == 0 ? HostBox : PortBox.Text.Length == 0 ? PortBox : LoginBox.Text.Length == 0 ? LoginBox : (Control)PasswordBox;
        empty.Focus(FocusState.Programmatic);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter)
            return;
        e.Handled = true;
        if (ReferenceEquals(sender, HostBox))
            PortBox.Focus(FocusState.Keyboard);
        else if (ReferenceEquals(sender, PortBox))
            LoginBox.Focus(FocusState.Keyboard);
        else if (ReferenceEquals(sender, LoginBox))
            PasswordBox.Focus(FocusState.Keyboard);
        else
            _ = SignInAsync();
    }

    private void OnSignIn(object sender, RoutedEventArgs e) => _ = SignInAsync();

    private async Task SignInAsync()
    {
        if (Session is not { State: SessionState.SignedOut } session || !SignInButton.IsEnabled)
            return;
        var address = ConsoleSession.AddressOf(HostBox.Text, PortBox.Text);
        (_problem, var wrong) = ConsoleSession.HostOf(HostBox.Text) is null ? (Strings.EnterHost, HostBox)
            : ConsoleSession.PortOf(PortBox.Text) is null ? (Strings.EnterPort, PortBox)
            : LoginBox.Text.Length == 0 ? (Strings.EnterLogin, LoginBox)
            : ((string?)null, (Control?)null);
        if (wrong is not null)
        {
            ShowProblem();
            wrong.Focus(FocusState.Programmatic);
            return;
        }

        // The password stays in its box until there is a server to send it to.
        _choosing = true;
        ShowState();
        (var server, _problem) = await ConsoleSession.ServerAtAsync(address!, ServerFor);
        _choosing = false;
        ShowState();
        if (server is null)
        {
            PasswordBox.Focus(FocusState.Programmatic);
            return;
        }

        var password = PasswordBox.Password;
        PasswordBox.Password = "";
        if (!await session.SignInAsync(server, LoginBox.Text, password))
            PasswordBox.Focus(FocusState.Programmatic);
    }
}
