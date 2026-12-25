using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Nodi.GuiConsole;

// The actions of the selected node: which are offered and why the others are not, the dialog for the arguments, and the results.
public sealed partial class ConsoleView
{
    private bool _invoking;

    /// <summary>Whether the account may invoke the action on the node, as far as the console can tell from the copy (Type descriptions, "What a client does with it").</summary>
    /// <returns>Null: the console cannot tell, because the account does not read what a condition of the action depends on. The server decides.</returns>
    public bool? MayInvoke(Uuid node, string action)
        => ActionOf(node, action) is var (found, type, info) ? Offers.MayInvoke(found, type, info) : false;

    /// <summary>Invokes the action on the node, if the copy has both: asks for its arguments first if it has any, and then shows what became of it.</summary>
    public void Invoke(Uuid node, string action)
    {
        if (ActionOf(node, action) is var (_, _, info))
            _ = InvokeAsync(node, info);
    }

    private (Node Node, TypeInfo Type, ActionInfo Action)? ActionOf(Uuid node, string action)
        => Copy is { } copy && copy.Find(node) is { } found && Description.Of(copy.Schema).FindType(found.Type.Name) is { } type && type.FindAction(action) is { } info
            ? (found, type, info)
            : null;

    /// <summary>The actions of the selected node that the account holds the permission for: a button for each, and next to it why it is not available, or that the console cannot tell.</summary>
    private void ShowActions()
    {
        ActionGrid.Children.Clear();
        ActionGrid.RowDefinitions.Clear();
        var copy = Copy;
        var node = _selected is { } id ? copy?.Find(id) : null;
        var type = node is null ? null : Description.Of(copy!.Schema).FindType(node.Type.Name);
        var offers = node is null || type is null ? [] : Actions.OffersOf(node, type);
        ActionsTab.Visibility = offers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (offers.Count == 0 && Tabs.SelectedItem == ActionsTab)
            Tabs.SelectedItem = PropertiesTab;
        foreach (var offer in offers)
        {
            var button = new Button { Content = offer.Action.DisplayName, IsEnabled = offer.May != false && !_invoking, HorizontalAlignment = HorizontalAlignment.Stretch };
            ToolTipService.SetToolTip(button, offer.Action.Name);
            var action = offer.Action;
            button.Click += (_, _) => _ = InvokeAsync(node!.Id, action);
            Add(ActionGrid, button, 0);
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Secondary };
            switch (offer.May)
            {
                case false:
                    note.Text = offer.Why ?? "";
                    break;
                case null:
                    note.Text = Strings.CannotTell;
                    note.Foreground = Tertiary;
                    break;
            }
            Add(ActionGrid, note, 1);
            ActionGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
    }

    private void ShowOutcome(InfoBarSeverity severity, string title, string? message = null)
    {
        OutcomeBar.Severity = severity;
        OutcomeBar.Title = title;
        OutcomeBar.Message = message ?? "";
        OutcomeBar.IsOpen = true;
    }

    /// <summary>Asks for the arguments, if the action has any, invokes it, and shows what became of it.</summary>
    private async Task InvokeAsync(Uuid node, ActionInfo action)
    {
        if (_invoking || Session?.Connection is not { } connection || Copy is not { } copy || IsDialogOpen())
            return;
        _invoking = true;
        OutcomeBar.IsOpen = false;
        ShowActions();
        try
        {
            var answer = action.Arguments.Count > 0 ? await AskAndInvokeAsync(connection, copy, node, action) : await connection.InvokeAsync(node, action.Name, null);
            if (answer is not null)
                await ShowResultsAsync(action, answer);
        }
        catch (Refused refused)
        {
            var texts = new ProblemTexts(copy) { FieldOf = p => p.Node is null && p.Property is { } name ? action.Arguments.FirstOrDefault(a => a.Name == name) : null };
            ShowOutcome(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture, Strings.ActionRefused, action.DisplayName), texts.TextOf(refused));
        }
        catch (Failed failed)
        {
            ShowOutcome(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture, Strings.ActionFailed, action.DisplayName), failed.Message);
        }
        catch (Exception x) when (x is ConnectionLost or ObjectDisposedException or InvalidOperationException)
        {
            ShowOutcome(InfoBarSeverity.Warning, action.DisplayName, Strings.NoAnswer);
        }
        finally
        {
            _invoking = false;
            ShowActions();
        }
    }

    /// <summary>What the console says about a refusal, in its own texts where it has them.</summary>
    private string TextOf(Refused refused) => Copy is { } copy ? new ProblemTexts(copy).TextOf(refused) : refused.Message;

    /// <summary>Whether a dialog is open, since a window shows one at a time.</summary>
    private bool IsDialogOpen() => XamlRoot is null || VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(p => p.Child is ContentDialog);

    /// <summary>A dialog with a field for each argument, which start from the initial values that <c>action_form</c> gives.</summary>
    /// <returns>The answer. Null: the user cancelled.</returns>
    private async Task<Answer?> AskAndInvokeAsync(NodiConnection connection, Reader copy, Uuid node, ActionInfo action)
    {
        var initial = await connection.ActionFormAsync(node, action.Name, null);
        var form = new ArgumentForm(copy, node, action, initial.Arguments.ToJson());
        Answer? answer = null;
        var sent = await FillInAsync(form, copy, action.DisplayName, action.DisplayName, initial.Problems,
            async () => (await connection.ActionFormAsync(node, action.Name, form.ToJson())).Problems,
            async () => answer = await connection.InvokeAsync(node, action.Name, form.ToJson()));
        return sent is null ? throw new ConnectionLost() : answer;
    }

    /// <summary>
    /// A dialog in which the user fills in the fields of a form. While the user changes them, the server is asked what is wrong with
    /// them; when the user confirms, the form is sent, and the dialog stays open if the server refuses.
    /// </summary>
    /// <param name="check">Asks the server what is wrong with what the user has entered, without changing anything.</param>
    /// <param name="send">Sends what the user has entered.</param>
    /// <returns>Whether it was sent. Null: its answer did not arrive, so it may have been.</returns>
    private async Task<bool?> FillInAsync(ValuesForm form, Reader copy, string title, string confirm, IReadOnlyList<Problem> initial,
        Func<Task<IReadOnlyList<Problem>>> check, Func<Task> send)
    {
        var tried = false;
        // Until the user first confirms, what the server finds is shown only at the fields that the user has changed.
        void Show(IReadOnlyList<Problem> problems)
            => form.Show(tried ? problems : [.. problems.Where(p => p.Property is not { } name || form.FieldOf(name) is not { IsDirty: false })]);
        Show(initial);

        var bar = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        void ShowBar(string? text)
        {
            bar.Message = text ?? "";
            bar.IsOpen = text is not null;
        }
        var texts = form.TextsIn(copy);
        void ShowProblems() => ShowBar(form.Problems.Count > 0 ? texts.TextOf(form.Problems) : null);
        ShowProblems();
        form.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ValuesForm.Problems))
                ShowProblems();
        };

        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 200 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        using var left = new CancellationTokenSource();
        var context = ContextOf(copy, texts, left.Token);
        foreach (var field in form.Fields)
        {
            var name = new TextBlock { Text = field.Property.DisplayName, Foreground = Secondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            ToolTipService.SetToolTip(name, field.Property.Name);
            Add(grid, name, 0);
            Add(grid, FieldView(field, context, texts), 1);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            // As wide as a dialog is at most, so that the fields are not only as wide as what they hold.
            Content = new ScrollViewer { Content = new StackPanel { Spacing = 8, MinWidth = 480, Children = { bar, grid } } },
            PrimaryButtonText = confirm,
            CloseButtonText = Strings.Cancel,
            DefaultButton = ContentDialogButton.Primary,
        };

        long request = 0;
        async Task CheckAsync()
        {
            var mine = ++request;
            if (form.Error is not null)
                return;   // shown at its field
            try
            {
                var problems = await check();
                if (mine == request)
                    Show(problems);
            }
            catch (Refused refused)
            {
                if (mine == request)
                    Show(refused.Problems);
            }
            catch (Exception x) when (x is ConnectionLost or ObjectDisposedException or InvalidOperationException or Failed)
            {
                // asked again after the next change
            }
        }
        var checking = OneShot(Pause, () => _ = CheckAsync());
        form.Edited += (_, _) =>
        {
            ShowBar(null);
            checking.Stop();
            checking.Start();
        };

        bool? sent = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                tried = true;
                checking.Stop();
                request++;   // an answer to a check that is still on its way is out of date
                if (form.Error is { } error)
                {
                    ShowBar(string.Format(CultureInfo.CurrentCulture, Strings.CannotApply, error));
                    args.Cancel = true;
                    return;
                }
                sender.IsPrimaryButtonEnabled = false;
                await send();
                sent = true;
            }
            catch (Refused refused)
            {
                Show(refused.Problems);
                if (refused.Problems.Count == 0)
                    ShowBar(refused.Message);
                args.Cancel = true;
            }
            catch (Failed failed)
            {
                ShowBar(failed.Message);
                args.Cancel = true;
            }
            catch (Exception x) when (x is ConnectionLost or ObjectDisposedException or InvalidOperationException)
            {
                sent = null;   // the dialog closes, so that it is not sent twice
            }
            finally
            {
                sender.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch (COMException)
        {
            return false;   // another dialog opened meanwhile
        }
        finally
        {
            checking.Stop();
            request++;
            left.Cancel();   // the uploads for the form
        }
        return sent;
    }

    /// <summary>The results in a dialog, if the action has any; otherwise that it is done.</summary>
    private async Task ShowResultsAsync(ActionInfo action, Answer answer)
    {
        if (action.Results.Count == 0 || Copy is not { } copy)
        {
            ShowOutcome(InfoBarSeverity.Success, string.Format(CultureInfo.CurrentCulture, Strings.ActionDone, action.DisplayName));
            return;
        }
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 200 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (name, text) in Actions.RowsOf(copy, action, answer.Results.ToJson()))
        {
            Add(grid, new TextBlock { Text = name, Foreground = Secondary, TextWrapping = TextWrapping.Wrap }, 0);
            Add(grid, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, 1);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = string.Format(CultureInfo.CurrentCulture, Strings.ActionResults, action.DisplayName),
            Content = new ScrollViewer { Content = grid },
            CloseButtonText = Strings.Close,
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (COMException)
        {
            ShowOutcome(InfoBarSeverity.Success, string.Format(CultureInfo.CurrentCulture, Strings.ActionDone, action.DisplayName));
        }
    }
}
