using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Queueify.Models;
using Queueify.Services;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Queueify;

public sealed partial class MainWindow
{
    // ───────────────────────── Edit a saved album ─────────────────────────

    private void OnQueueKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.F2) return;
        // The row holding the focus (itself, or one of its buttons), else the selected one.
        var item = (e.OriginalSource as SelectorItem)?.Content as BacklogItem
            ?? (e.OriginalSource as FrameworkElement)?.Tag as BacklogItem
            ?? ((ListViewBase)sender).SelectedItem as BacklogItem;
        if (item == null) return;
        e.Handled = true;
        Edit(item);
    }

    private async void Edit(BacklogItem item)
    {
        try
        {
            await ShowEditAsync(item.Uid, item.Album);
        }
        catch (Exception ex)
        {
            ShowToast(Loc.F("sync.err.other", ex.Message), severity: InfoBarSeverity.Warning);
        }
    }

    private async Task ShowEditAsync(string uid, string name)
    {
        if (_dialogOpen) return;
        // Read again: a sync may have changed or deleted it since the list was drawn.
        if (_store.FindByUid(uid) is not { Deleted: false } stored)
        {
            ReloadQueue();
            ShowToast(Loc.F("edit.gone", name), severity: InfoBarSeverity.Informational);
            return;
        }

        static TextBox Field(string header, string id, int maxLength)
        {
            var box = new TextBox { Header = header, MaxLength = maxLength };
            AutomationProperties.SetAutomationId(box, id);
            return box;
        }

        var artist = Field(Loc.T("web.add.artist"), "EditArtist", 500);
        var album = Field(Loc.T("web.add.album"), "EditAlbum", 500);
        var year = Field(Loc.T("web.add.year"), "EditYear", 4);
        var magazine = Field(Loc.T("pane.magazine"), "EditMagazine", SourceBox.MaxLength);
        var find = Field(Loc.T("edit.find"), "EditFind", SearchBox.MaxLength);
        find.PlaceholderText = Loc.T("edit.find.placeholder");

        var linked = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(linked, "EditLink");
        var unlink = new HyperlinkButton { Content = Loc.T("edit.remove_link") };
        AutomationProperties.SetAutomationId(unlink, "EditRemoveLink");
        var search = new Button { Content = Loc.T("edit.search"), VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetAutomationId(search, "EditSearch");
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var status = Paragraph("");
        var errors = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = false };
        var choices = new ListView
        {
            ItemTemplate = (DataTemplate)Root.Resources["ChoiceTemplate"],
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            MaxHeight = 300,
        };
        AutomationProperties.SetAutomationId(choices, "EditResults");
        var problem = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };
        AutomationProperties.SetAutomationId(problem, "EditProblem");

        static Grid Row(FrameworkElement first, FrameworkElement second, GridLength firstWidth, GridLength secondWidth)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = firstWidth });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = secondWidth });
            Grid.SetColumn(second, 1);
            grid.Children.Add(first);
            grid.Children.Add(second);
            return grid;
        }

        var star = new GridLength(1, GridUnitType.Star);
        var panel = new StackPanel { Spacing = 10, Width = 480 };
        foreach (var part in new UIElement[]
        {
            artist, album, Row(year, magazine, new GridLength(96), star), Row(linked, unlink, star, GridLength.Auto),
            Row(find, search, star, GridLength.Auto), progress, status, errors, choices, problem,
        })
            panel.Children.Add(part);

        var dialog = new ContentDialog
        {
            Title = Loc.T("edit.title"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = Loc.T("edit.save"),
            CloseButtonText = Loc.T("dialog.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
        };

        var links = default(AlbumLinks);
        AlbumFields Read() => new(artist.Text, album.Text, year.Text, magazine.Text, links);

        void Refuse(string? why)
        {
            problem.Message = why ?? "";
            problem.IsOpen = why != null;
        }
        void Validate()
        {
            var why = Read().Problem;
            dialog.IsPrimaryButtonEnabled = why == null;
            Refuse(why);
        }
        void ShowLinks()
        {
            linked.Text = links.Label;
            unlink.Visibility = links.Any ? Visibility.Visible : Visibility.Collapsed;
        }
        void Fill(AlbumFields fields)
        {
            (artist.Text, album.Text, year.Text, magazine.Text, links) = fields;
            ShowLinks();
            Validate();
        }
        void Say(string text)
        {
            status.Text = text;
            if (text.Length > 0) Announce(status, text, "QueueifyEdit");
        }

        Fill(AlbumFields.Of(stored));
        // As the boxes hold it, so that only what the user changes counts as a change.
        var opened = Read();
        find.Text = opened.Query;

        foreach (var box in new[] { artist, album, year, magazine }) box.TextChanged += (_, _) => Validate();
        unlink.Click += (_, _) =>
        {
            links = default;
            ShowLinks();
            Say(links.Label);
            find.Focus(FocusState.Programmatic);
        };

        CancellationTokenSource? cts = null;
        async Task FindAsync()
        {
            var raw = find.Text.Trim();
            if (raw.Length == 0) return;
            cts?.Cancel();
            var mine = cts = new CancellationTokenSource();
            choices.ItemsSource = null;
            errors.IsOpen = false;
            progress.Visibility = Visibility.Collapsed;
            // A link gets its own answer, which says whose keys it needs.
            if (!_settings.AnyCatalogConfigured && AlbumLink.Parse(raw) == null)
            {
                Say(Loc.T("search.no_service"));
                return;
            }
            progress.Visibility = Visibility.Visible;
            Say(Loc.T("search.searching"));
            try
            {
                if (await CatalogSearch.RunAsync(_catalogs, _settings, raw, mine.Token) is not { } outcome || mine.IsCancellationRequested) return;
                AlbumEdit.Mark(outcome.Results, _store.LoadAll(), uid);
                choices.ItemsSource = Items(outcome.Results);
                Say(AlbumEdit.Status(outcome.Results, outcome.FromLink));
                errors.Message = string.Join("\n", outcome.Errors);
                errors.IsOpen = outcome.Errors.Count > 0;
                if (errors.IsOpen) Announce(errors, errors.Message, "QueueifyEdit");
            }
            catch (Exception ex)
            {
                Say(Loc.F("search.unexpected", ex.Message));
            }
            if (cts == mine) progress.Visibility = Visibility.Collapsed;
        }

        search.Click += async (_, _) => await FindAsync();
        // Handled before the dialog sees it: here Enter searches, it doesn't save.
        find.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            await FindAsync();
        };
        find.Paste += async (_, e) => await PasteLinesAsync(find, e, Say);
        // The same on a result: Enter picks it, and must not save as well.
        choices.GotFocus += (_, _) => dialog.DefaultButton = ContentDialogButton.None;
        choices.LostFocus += (_, _) => dialog.DefaultButton = ContentDialogButton.Primary;
        choices.ContainerContentChanging += (_, args) =>
        {
            if (args.Item is AlbumResult r)
                AutomationProperties.SetName(args.ItemContainer, string.Join(", ", new[] { r.Title, r.Details, r.QueueState }.Where(s => !string.IsNullOrEmpty(s))));
        };
        choices.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is not AlbumResult r) return;
            if (!r.CanAdd)
            {
                Say(Loc.F("search.already_saved", r.Title, r.QueueState!));
                return;
            }
            Fill(Read().Choosing(r));
            choices.ItemsSource = null;
            Say(Loc.F("edit.filled", r.Title));
            // Back to the top: the filled fields are there to check, and Enter saves them.
            artist.Focus(FocusState.Programmatic);
        };

        AlbumEditResult? saved = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var edited = Read();
            if (edited.Problem != null)
            {
                args.Cancel = true;
                return;
            }
            try
            {
                saved = AlbumEdit.Save(_store, uid, opened, edited);
                if (saved.Outcome != EditOutcome.Duplicate) return;
                Refuse(Loc.F("search.already_saved", saved.Other!.Album, QueueView.StateOf(saved.Other)!));
            }
            catch (Exception ex)
            {
                Refuse(Loc.F("sync.err.disk", ex.Message));
            }
            args.Cancel = true;
            Announce(problem, problem.Message, "QueueifyEdit");
        };

        await ShowDialogAsync(dialog);
        cts?.Cancel();

        if (saved is { Outcome: EditOutcome.Saved, Item: { } now } done)
        {
            ReloadQueue();
            ShowToast(Loc.F("edit.saved", now.Album), undo: () =>
            {
                AlbumEdit.Undo(_store, done);
                ReloadQueue();
            });
        }
        else if (saved?.Outcome == EditOutcome.Deleted)
        {
            ReloadQueue();
            ShowToast(Loc.F("edit.gone", stored.Album), severity: InfoBarSeverity.Informational);
        }
        SelectAlbum(uid);
    }

    /// <summary>Selects an album and puts the keyboard on it; on the filter when the list no longer shows it.</summary>
    private void SelectAlbum(string uid)
    {
        ListViewBase view = _ui.CoverView ? QueueGrid : QueueList;
        if (view.Items.OfType<BacklogItem>().FirstOrDefault(i => i.Uid == uid) is not { } item)
        {
            FilterBox.Focus(FocusState.Programmatic);
            return;
        }
        view.SelectedItem = item;
        view.ScrollIntoView(item);
        // The row may not exist yet after the list was drawn again.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => (view.ContainerFromItem(item) as Control)?.Focus(FocusState.Programmatic));
    }
}
