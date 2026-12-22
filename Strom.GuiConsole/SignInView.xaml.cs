using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Strom.GuiConsole;

/// <summary>Signs a session in: the address of the server, a login and a password. It shows the session's address and login when it has them.</summary>
public sealed partial class SignInView : UserControl
{
    /// <summary>The session that it signs in.</summary>
    public static readonly DependencyProperty SessionProperty = DependencyProperty.Register(nameof(Session), typeof(ConsoleSession), typeof(SignInView),
        new PropertyMetadata(null, (view, e) => ((SignInView)view).OnSessionChanged((ConsoleSession?)e.OldValue, (ConsoleSession?)e.NewValue)));

    private readonly DispatcherQueueTimer _countdown;
    private string? _problem;   // what the view itself found wrong with what was typed

    /// <summary>Creates the view.</summary>
    public SignInView()
    {
        InitializeComponent();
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
            ServerBox.Text = address.ToString();
        if (Session?.Login is { } login)
            LoginBox.Text = login;
    }

    private void ShowState()
    {
        var busy = Session?.State == SessionState.SigningIn;
        ServerBox.IsEnabled = LoginBox.IsEnabled = PasswordBox.IsEnabled = !busy;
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
        SignInButton.IsEnabled = Session?.State == SessionState.SignedOut && wait <= TimeSpan.Zero;
    }

    private void FocusFirstEmpty()
    {
        var empty = ServerBox.Text.Length == 0 ? ServerBox : LoginBox.Text.Length == 0 ? LoginBox : (Control)PasswordBox;
        empty.Focus(FocusState.Programmatic);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter)
            return;
        e.Handled = true;
        if (ReferenceEquals(sender, ServerBox))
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
        var address = ConsoleSession.AddressOf(ServerBox.Text);
        _problem = address is null ? Strings.EnterAddress : LoginBox.Text.Length == 0 ? Strings.EnterLogin : null;
        if (_problem is not null)
        {
            ShowProblem();
            (address is null ? ServerBox : LoginBox).Focus(FocusState.Programmatic);
            return;
        }
        var password = PasswordBox.Password;
        PasswordBox.Password = "";
        if (!await session.SignInAsync(new StromServer(address!), LoginBox.Text, password))
            PasswordBox.Focus(FocusState.Programmatic);
    }
}
