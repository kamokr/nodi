using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Nodi.GuiConsole;

// Files: choosing one for a field, which uploads it, and saving one that a property of the selected node names.
public sealed partial class ConsoleView
{
    private CancellationTokenSource _saving = new();   // cancelled when the session's connection is another one, or none

    /// <summary>Lets the user choose a file that the field can hold, and uploads it.</summary>
    /// <param name="left">When the user leaves the form.</param>
    private async Task ChooseFileAsync(FileEditor editor, ProblemTexts texts, CancellationToken left)
    {
        if (Session?.Connection is not { } connection || XamlRoot is not { } root)
            return;
        var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId);
        foreach (var extension in Files.ExtensionsOf(editor.Property.Accept) ?? ["*"])
            picker.FileTypeFilter.Add(extension);
        if (await picker.PickSingleFileAsync() is { } chosen && !left.IsCancellationRequested)
            await editor.UploadAsync(connection, chosen.Path, texts, left);
    }

    /// <summary>The files that a property of the selected node names: each is saved when the user clicks it.</summary>
    private FrameworkElement FilesOf(PropertyRow row, Uuid node)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 260 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var link in row.Files)
        {
            if (link.Of is { } of)
            {
                var target = new HyperlinkButton { Content = of.Label, Padding = new Thickness(0, 2, 0, 2), Margin = new Thickness(0, 0, 12, 0) };
                target.Click += (_, _) => Reveal(of.Id);
                Add(grid, target, 0);
            }
            else if (link.Key is { } key)
                Add(grid, new TextBlock { Text = key, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }, 0);
            var save = new HyperlinkButton { Content = Files.TextOf(link.File), Padding = new Thickness(0, 2, 0, 2) };
            ToolTipService.SetToolTip(save, string.Format(CultureInfo.CurrentCulture, Strings.SaveFile, link.File.Name));
            save.Click += (_, _) => _ = SaveFileAsync(node, row.Property, link.File);
            Add(grid, save, 1);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        return grid;
    }

    /// <summary>Asks where to save a file, and saves it. A bar shows the progress, and then what became of it.</summary>
    private async Task SaveFileAsync(Uuid node, PropertyInfo property, FileRef file)
    {
        if (Session?.Connection is not { } connection || Copy is not { } copy || XamlRoot is not { } root)
            return;
        var left = _saving.Token;
        var name = Files.LocalNameOf(file);
        var picker = new FileSavePicker(root.ContentIslandEnvironment.AppWindowId) { SuggestedFileName = name };
        if (Path.GetExtension(name) is { Length: > 1 } extension)
            picker.FileTypeChoices.Add(string.Format(CultureInfo.CurrentCulture, Strings.FileOfType, extension[1..].ToUpperInvariant()), [extension]);
        if (await picker.PickSaveFileAsync() is not { } chosen || left.IsCancellationRequested)
            return;

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(left);
        var received = new ProgressBar { Maximum = Math.Max(file.Size, 1), Margin = new Thickness(0, 0, 0, 12) };
        var cancel = new Button { Content = Strings.Cancel };
        cancel.Click += (_, _) => cancelled.Cancel();
        var bar = new InfoBar { IsOpen = true, IsClosable = false, Margin = new Thickness(0, 4, 0, 0), Title = string.Format(CultureInfo.CurrentCulture, Strings.SavingFile, file.Name), Content = received, ActionButton = cancel };
        bar.Closed += (_, _) => SavingBars.Children.Remove(bar);
        SavingBars.Children.Add(bar);
        try
        {
            await Files.SaveAsync(connection, node, property.Name, file, chosen.Path, new Progress<long>(bytes => received.Value = bytes), cancelled.Token);
            Finish(InfoBarSeverity.Success, Strings.FileSaved, chosen.Path);
        }
        catch (Exception) when (cancelled.IsCancellationRequested)
        {
            SavingBars.Children.Remove(bar);
        }
        catch (Exception e)
        {
            Finish(InfoBarSeverity.Error, Strings.NotSaved, e is Refused { Why: Why.NotFound } ? Strings.FileGone : Files.MessageOf(e, new ProblemTexts(copy)));
        }

        void Finish(InfoBarSeverity severity, string title, string message)
        {
            (bar.Severity, bar.Title, bar.Message) = (severity, string.Format(CultureInfo.CurrentCulture, title, file.Name), message);
            (bar.Content, bar.ActionButton, bar.IsClosable) = (null, null, true);
        }
    }

    /// <summary>Another connection, or none: what is being saved from this one is cancelled.</summary>
    private void StopSaving()
    {
        _saving.Cancel();
        _saving = new CancellationTokenSource();
        SavingBars.Children.Clear();
    }

    /// <summary>What became of files that were saved is no longer shown once the user selects another node.</summary>
    private void ForgetSaved()
    {
        foreach (var bar in SavingBars.Children.OfType<InfoBar>().Where(b => b.IsClosable).ToList())
            SavingBars.Children.Remove(bar);
    }
}
