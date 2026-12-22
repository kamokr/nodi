using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Strom.GuiConsole;

// Creating a node under the selected one, and deleting the selected one.
public sealed partial class ConsoleView
{
    /// <summary>The types of which the user may create a node under the selected one, in the menu of the command New.</summary>
    private void ShowNewMenu(Reader? copy, Node? node)
    {
        NewMenu.Items.Clear();
        var types = node is null || _editing is not null ? [] : Description.Of(copy!.Schema).Types.Where(t => Offers.MayCreate(node, t)).OrderBy(t => t.DisplayName, StringComparer.CurrentCulture).ToList();
        foreach (var type in types)
        {
            var item = new MenuFlyoutItem { Text = type.DisplayName };
            ToolTipService.SetToolTip(item, type.Name);
            var parent = node!.Id;
            item.Click += (_, _) => _ = CreateAsync(parent, type);
            NewMenu.Items.Add(item);
        }
        NewButton.Visibility = types.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// A dialog with a field for each property that the account may write on the new node, which start from the facts that <c>form</c>
    /// gives for the creation (Type descriptions, "What a client does with it"). The new node is selected once it is created.
    /// </summary>
    private async Task CreateAsync(Uuid parent, TypeInfo type)
    {
        if (_invoking || _editing is not null || Session?.Connection is not { } connection || Copy is not { } copy || IsDialogOpen())
            return;
        _invoking = true;
        OutcomeBar.IsOpen = false;
        var id = Uuid.NewRandom();
        try
        {
            var initial = await connection.FormAsync(w => w.Create(type.Name, parent, null, id));
            var form = new CreationForm(copy, parent, type, id, initial.Facts);
            var sent = await FillInAsync(form, copy, string.Format(CultureInfo.CurrentCulture, Strings.NewOf, type.DisplayName), Strings.Create, initial.Problems,
                async () => (await connection.FormAsync(form.WriteTo)).Problems,
                () => connection.WriteAsync(form.WriteTo));   // when it returns, the copy holds the new node (G8)
            if (sent is null)
                ShowOutcome(InfoBarSeverity.Warning, string.Format(CultureInfo.CurrentCulture, Strings.NewOf, type.DisplayName), Strings.NoAnswer);
            else if (sent == true)
            {
                _invoking = false;
                Reveal(id);
            }
        }
        catch (Refused refused)
        {
            ShowOutcome(InfoBarSeverity.Error, Strings.NotCreated, new ProblemTexts(copy) { Created = (id, type) }.TextOf(refused));
        }
        catch (Failed failed)
        {
            ShowOutcome(InfoBarSeverity.Error, Strings.NotCreated, failed.Message);
        }
        catch (Exception x) when (x is ConnectionLost or ObjectDisposedException or InvalidOperationException)
        {
            ShowOutcome(InfoBarSeverity.Warning, string.Format(CultureInfo.CurrentCulture, Strings.NewOf, type.DisplayName), Strings.NoAnswer);
        }
        finally
        {
            _invoking = false;
        }
    }

    /// <summary>Deletes the selected node, with what goes with it (N4), once the user confirms; its parent is selected then.</summary>
    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_invoking || _editing is not null || _selected is not { } id || Copy?.Find(id) is not { } node || Session?.Connection is not { } connection || IsDialogOpen())
            return;
        var label = NodeTree.LabelOf(node);
        var parent = node.Parent?.Id;   // null: the account does not see it
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = string.Format(CultureInfo.CurrentCulture, Strings.DeleteTitle, label),
            Content = new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, Strings.DeleteText, label), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Delete,
            CloseButtonText = Strings.Cancel,
            DefaultButton = ContentDialogButton.Close,
        };
        _invoking = true;
        OutcomeBar.IsOpen = false;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
            await connection.WriteAsync(w => w.Delete(id));
            _invoking = false;
            if (parent is { } above)
                Reveal(above);
            ShowOutcome(InfoBarSeverity.Success, string.Format(CultureInfo.CurrentCulture, Strings.Deleted, label));
        }
        catch (COMException)
        {
            // another dialog opened meanwhile
        }
        catch (Refused refused)
        {
            ShowOutcome(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture, Strings.NotDeleted, label), TextOf(refused));
        }
        catch (Failed failed)
        {
            ShowOutcome(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture, Strings.NotDeleted, label), failed.Message);
        }
        catch (Exception x) when (x is ConnectionLost or ObjectDisposedException or InvalidOperationException)
        {
            ShowOutcome(InfoBarSeverity.Warning, label, Strings.NoAnswer);
        }
        finally
        {
            _invoking = false;
        }
    }
}
