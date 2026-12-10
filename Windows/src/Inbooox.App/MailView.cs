using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Inbooox.Core;

namespace Inbooox.App;

/// <summary>Lista di messaggi virtualizzata: le righe si costruiscono solo per quelle visibili.</summary>
public sealed class MessageList : ListBox
{
    public Func<MailSummary, FrameworkElement> BuildRow { get; set; } = _ => new TextBlock();

    public MessageList()
    {
        SelectionMode = SelectionMode.Extended;
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ListBoxItem container && item is MailSummary m)
        {
            container.Content = BuildRow(m);
            container.Padding = new Thickness(10, 8, 10, 8);
            container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
    }
}

/// <summary>Posta: cartelle e spazi a sinistra, lista dei messaggi al centro, lettura a destra.</summary>
public sealed class MailView : Grid
{
    private const string DragFormat = "InboooxMessageIds";
    private readonly AppModel _model = App.Model;
    private readonly StackPanel _folders = new() { Margin = new Thickness(8, 4, 8, 12) };
    private readonly MessageList _list = new();
    private readonly StackPanel _listHeader = new();
    private readonly ContentControl _listBody = new();
    private readonly MessageView _reader = new();
    private readonly ContentControl _trackingHost = new();
    private readonly Grid _readerStack = new();
    private readonly ContentControl _readerHost = new();
    private readonly StackPanel _commands = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = Ui.Title("", 20);
    private readonly TextBlock _subtitle = Ui.Caption("", false);
    private readonly TextBox _search = Ui.Field(placeholder: "Cerca nella posta");
    private bool _syncingSelection;
    private Point _dragStart;

    public MailView()
    {
        _search.Width = 260;
        _search.TextChanged += (_, _) => _model.SearchText = _search.Text;
        var searchBox = Ui.Columns((Ui.Glyph(Ui.GSearch, 14).Res(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush").WithMargin(0, 0, 8, 0), Ui.Auto), (_search, Ui.Star));

        // Barra superiore: titolo della casella, comandi e ricerca.
        var titleBlock = Ui.Column(0, _title, _subtitle);
        var top = Ui.Columns((titleBlock.WithMargin(0, 0, 24, 0), Ui.Px(260)), (_commands, Ui.Star), (searchBox, Ui.Auto));
        top.Margin = new Thickness(20, 12, 16, 10);

        // Colonna delle cartelle.
        var compose = Ui.Button("Nuovo messaggio", () => Compose.New(), Ui.GEdit, primary: true);
        compose.HorizontalAlignment = HorizontalAlignment.Stretch;
        compose.Margin = new Thickness(12, 4, 12, 8);
        var folderPane = Ui.Rows((compose, Ui.Auto), (Ui.Scroll(_folders), Ui.Star));

        // Colonna della lista.
        _list.BuildRow = Row;
        _list.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection) return;
            _model.SelectedIds = _list.SelectedItems.OfType<MailSummary>().Select(m => m.Id).ToHashSet();
        };
        _list.KeyDown += (_, e) => { if (e.Key == Key.Delete) _model.Trash(_model.SelectedIds); };
        _list.ContextMenuOpening += (_, e) => { if (_model.SelectedIds.Count == 0) e.Handled = true; else _list.ContextMenu = ListMenu(); };
        _list.ContextMenu = new ContextMenu();
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(null);
        _list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _model.SelectedIds.Count == 0) return;
            var d = e.GetPosition(null) - _dragStart;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (e.OriginalSource is DependencyObject src && ItemsControl.ContainerFromElement(_list, src) is ListBoxItem)
                DragDrop.DoDragDrop(_list, new DataObject(DragFormat, string.Join("\n", _model.SelectedIds)), DragDropEffects.Move | DragDropEffects.Copy);
        };
        var listPane = Ui.Rows((_listHeader, Ui.Auto), (_listBody, Ui.Star));
        listPane.SetResourceReference(BackgroundProperty, "LayerFillColorDefaultBrush");

        _readerStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _readerStack.RowDefinitions.Add(new RowDefinition { Height = Ui.Star });
        Grid.SetRow(_reader, 1);
        _readerStack.Children.Add(_trackingHost);
        _readerStack.Children.Add(_reader);
        _readerHost.Content = _readerStack;

        var splitter1 = new GridSplitter { Width = 1, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        splitter1.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var splitter2 = new GridSplitter { Width = 1, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        splitter2.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var columns = Ui.Columns((folderPane, Ui.Px(250)), (splitter1, Ui.Px(1)), (listPane, Ui.Px(390)), (splitter2, Ui.Px(1)), (_readerHost, Ui.Star));
        columns.ColumnDefinitions[0].MinWidth = 190;
        columns.ColumnDefinitions[2].MinWidth = 300;
        columns.ColumnDefinitions[4].MinWidth = 340;

        var page = Ui.Rows((top, Ui.Auto), (Ui.Divider(), Ui.Auto), (columns, Ui.Star));
        Children.Add(page);

        _model.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppModel.Messages): RenderList(); RenderCommands(); RenderHeader(); break;
                case nameof(AppModel.Folders) or nameof(AppModel.Spaces) or nameof(AppModel.SpaceCounts) or nameof(AppModel.Syncing) or nameof(AppModel.Accounts):
                    RenderFolders(); break;
                case nameof(AppModel.Selection): RenderFolders(); RenderHeader(); RenderList(); RenderReader(); break;
                case nameof(AppModel.Tracked): RenderList(); RenderReader(); break;
                case nameof(AppModel.TrackedSelection): RenderReader(); break;
                case nameof(AppModel.SelectedIds): SyncSelection(); RenderCommands(); RenderReader(); break;
                case nameof(AppModel.Opened) or nameof(AppModel.IsLoadingMessage): RenderReader(); RenderCommands(); break;
                case "Accent": RenderFolders(); RenderList(); break;
            }
        };
        RenderFolders();
        RenderHeader();
        RenderList();
        RenderCommands();
        RenderReader();
    }

    private IReadOnlySet<string> Ids => _model.SelectedIds;

    // MARK: Cartelle

    private void RenderFolders()
    {
        _folders.Children.Clear();
        var inboxUnread = _model.Folders.Where(f => f.Role == FolderRole.Inbox).Sum(f => f.Unread);
        _folders.Children.Add(SectionHeader("Preferiti"));
        _folders.Children.Add(NavItem("u:inbox", Ui.GMail, "Posta in arrivo", inboxUnread));
        _folders.Children.Add(NavItem("u:flagged", Ui.GFlag, "Contrassegnati", 0));
        _folders.Children.Add(NavItem("u:unread", Ui.GRead, "Non letti", 0));
        _folders.Children.Add(NavItem("u:trash", Ui.GDelete, "Cestino", 0));
        _folders.Children.Add(NavItem("u:tracked", Ui.GRead, "Tracciati", 0));

        _folders.Children.Add(SectionHeader("Spazi", "Nuovo spazio", () =>
        {
            if (Ui.Prompt("Nuovo spazio", "Nome") is { } name) _model.Save(new MailSpace { Name = name, ColorIndex = _model.Spaces.Count + 1 });
        }));
        foreach (var space in _model.Spaces)
        {
            var item = NavItem("s:" + space.Id, Ui.GTag, space.Name, _model.SpaceCounts.GetValueOrDefault(space.Id), Theme.PaletteColor(space.ColorIndex));
            item.ContextMenu = new ContextMenu
            {
                Items =
                {
                    Ui.Item("Rinomina…", () => { if (Ui.Prompt("Rinomina spazio", "Nome", space.Name) is { } n) { space.Name = n; _model.Save(space); } }, Ui.GEdit),
                    Ui.Item("Elimina spazio", () =>
                    {
                        if (Ui.Confirm("Eliminare lo spazio?", $"Le copie salvate in \"{space.Name}\" verranno eliminate. La posta sul server non viene toccata.", "Elimina"))
                            _model.Delete(space);
                    }, Ui.GDelete),
                },
            };
            AcceptDrop(item, ids => _model.AddToSpace(ids, space));
            _folders.Children.Add(item);
        }
        if (_model.Spaces.Count == 0)
        {
            var hint = Ui.Caption("Crea uno spazio per raccogliere le mail di un progetto, anche da account diversi.");
            hint.Margin = new Thickness(12, 2, 8, 6);
            _folders.Children.Add(hint);
        }

        foreach (var account in _model.Accounts)
        {
            var header = SectionHeader(account.Name + (_model.Syncing.Contains(account.Id) ? "  ·  sincronizzo…" : ""), $"Nuova cartella in {account.Name}", () =>
            {
                if (Ui.Prompt($"Nuova cartella in {account.Name}", "Nome") is { } name) _model.CreateFolder(name, account);
            }, Theme.PaletteColor(account.ColorIndex));
            _folders.Children.Add(header);
            foreach (var f in _model.FoldersOf(account.Id))
            {
                var item = NavItem("f:" + f.Id, Ui.RoleGlyph(f.Role), f.Name, f.Unread);
                AcceptDrop(item, ids => _model.Move(ids, f));
                _folders.Children.Add(item);
            }
        }
    }

    private static FrameworkElement SectionHeader(string title, string? addTip = null, Action? add = null, Color? dot = null)
    {
        var label = Ui.Text(title, 12, FontWeights.SemiBold, secondary: true);
        var left = dot is { } c ? Ui.Row(6, Ui.Dot(c, 7), label) : Ui.Row(0, label);
        UIElement right = add is null ? new Border() : Ui.IconButton(Ui.GAdd, addTip ?? "", add, 12).WithMargin(0, 0, 0, 0);
        if (right is Button b) { b.Width = 28; b.Height = 26; }
        var g = Ui.Columns((left, Ui.Star), (right, Ui.Auto));
        g.Margin = new Thickness(10, 14, 0, 2);
        g.MinHeight = 26;
        return g;
    }

    private Border NavItem(string key, string glyph, string title, int count, Color? tint = null)
    {
        var selected = _model.Selection == key;
        var icon = Ui.Glyph(glyph, 15);
        if (tint is { } t) icon.Foreground = new SolidColorBrush(t);
        else icon.SetResourceReference(TextBlock.ForegroundProperty, "InbooxAccentBrush");
        var label = Ui.Text(title, 14, selected ? FontWeights.SemiBold : FontWeights.Normal);
        var badge = Ui.Text(count > 0 ? count.ToString() : "", 12, FontWeights.SemiBold, secondary: !selected);
        var bar = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(2), Visibility = selected ? Visibility.Visible : Visibility.Hidden };
        bar.SetResourceReference(Border.BackgroundProperty, "InbooxAccentFillBrush");
        var content = Ui.Columns((bar.WithMargin(0, 0, 9, 0), Ui.Auto), (icon.WithMargin(0, 0, 12, 0), Ui.Auto), (label, Ui.Star), (badge.WithMargin(8, 0, 4, 0), Ui.Auto));
        var item = new Border { Child = content, Height = 36, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 1, 0, 1),
                                Padding = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        if (selected) item.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        item.MouseEnter += (_, _) => { if (_model.Selection != key) item.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorTertiaryBrush"); };
        item.MouseLeave += (_, _) => { if (_model.Selection != key) item.Background = Brushes.Transparent; };
        item.MouseLeftButtonUp += (_, _) => _model.Selection = key;
        Ui.AutomationName(item, count > 0 ? $"{title}, {count} non letti" : title);
        return item;
    }

    private void AcceptDrop(Border target, Action<IReadOnlySet<string>> onDrop)
    {
        target.AllowDrop = true;
        target.DragEnter += (_, e) => { if (e.Data.GetDataPresent(DragFormat)) target.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush"); };
        target.DragLeave += (_, _) => target.Background = Brushes.Transparent;
        target.Drop += (_, e) =>
        {
            target.Background = Brushes.Transparent;
            if (e.Data.GetData(DragFormat) is string text) onDrop(text.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet());
        };
    }

    // MARK: Lista

    private void RenderHeader()
    {
        _title.Text = _model.ListTitle;
        _subtitle.Text = _model.Messages.Count == 1 ? "1 messaggio" : $"{_model.Messages.Count} messaggi";
        _listHeader.Children.Clear();
        if (_model.ShowsFocusFilter && _model.SearchText.Length == 0)
        {
            var pills = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 10, 12, 8) };
            foreach (var (filter, label, glyph) in new[] { (FocusFilter.All, "Tutti", ""), (FocusFilter.Primary, "Principale", Ui.GContact), (FocusFilter.Other, "Altro", "") })
            {
                var selected = _model.Focus == filter;
                var content = Ui.Row(6, Ui.Glyph(glyph, 12), Ui.Text(label, 13, selected ? FontWeights.SemiBold : FontWeights.Normal));
                var pill = new ToggleButton { Content = content, IsChecked = selected, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0),
                                              ToolTip = filter switch { FocusFilter.Primary => "Messaggi di persone", FocusFilter.Other => "Newsletter e notifiche automatiche", _ => "Tutti i messaggi" } };
                pill.Click += (_, _) => _model.Focus = filter;
                Ui.AutomationName(pill, label);
                pills.Children.Add(pill);
            }
            _listHeader.Children.Add(pills);
        }
        if (_model.IsTrashSelected && _model.SearchText.Length == 0 && _model.Messages.Count > 0)
        {
            var bar = Ui.Columns((Ui.Caption("I messaggi restano qui finché non svuoti il cestino.").WithMargin(0, 0, 8, 0), Ui.Star),
                                 (Ui.Button("Svuota cestino…", () =>
                                 {
                                     if (Ui.Confirm("Svuotare il cestino?", "Tutti i messaggi nel cestino vengono eliminati definitivamente, anche dal server. L'operazione non si può annullare.", "Svuota"))
                                         _model.EmptyTrash();
                                 }, Ui.GDelete, danger: true), Ui.Auto));
            bar.Margin = new Thickness(12, 8, 12, 8);
            _listHeader.Children.Add(bar);
        }
        if (_listHeader.Children.Count > 0) _listHeader.Children.Add(Ui.Divider());
    }

    private void RenderList()
    {
        if (_model.Selection == "u:tracked") { _listBody.Content = TrackedList(); return; }
        if (_model.Messages.Count == 0)
        {
            var search = _model.SearchText.Length > 0;
            _listBody.Content = Ui.Empty(search ? Ui.GSearch : Ui.GMail, search ? "Nessun risultato" : "Nessun messaggio",
                search ? "Prova con altre parole." : _model.IsSpaceSelected ? "Trascina qui i messaggi, oppure usa \"Salva in uno spazio\"." : "Qui non c'è ancora posta.");
            return;
        }
        _syncingSelection = true;
        var items = new List<object>(_model.Messages);
        if (_model.CanLoadMore) items.Add(new Button { Content = "Carica altri messaggi", Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center });
        _list.ItemsSource = items;
        foreach (var b in items.OfType<Button>()) b.Click += (_, _) => _model.LoadMore();
        _list.SelectedItems.Clear();
        foreach (var m in _model.Messages.Where(m => Ids.Contains(m.Id))) _list.SelectedItems.Add(m);
        _syncingSelection = false;
        _listBody.Content = _list;
    }

    private void SyncSelection()
    {
        var current = _list.SelectedItems.OfType<MailSummary>().Select(m => m.Id).ToHashSet();
        if (current.SetEquals(Ids)) return;
        _syncingSelection = true;
        _list.SelectedItems.Clear();
        foreach (var m in _model.Messages.Where(m => Ids.Contains(m.Id))) _list.SelectedItems.Add(m);
        if (_list.SelectedItem is not null) _list.ScrollIntoView(_list.SelectedItem);
        _syncingSelection = false;
    }

    private FrameworkElement Row(MailSummary m)
    {
        var unread = m.IsUnread;
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 8, 0) };
        if (unread) dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "InbooxAccentFillBrush");
        var from = Ui.Text(m.From.Display.Length > 0 ? m.From.Display : "(mittente sconosciuto)", 14, unread ? FontWeights.SemiBold : FontWeights.Normal);
        var icons = new StackPanel { Orientation = Orientation.Horizontal };
        if (m.Flags.HasFlag(MailFlags.Answered)) icons.Children.Add(Ui.Glyph(Ui.GReply, 11).Res(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush").WithMargin(4, 0, 0, 0).Tip("Risposto"));
        if (_model.Tracked.Count > 0 && _model.Tracking(m.MessageId) is { } tracking) icons.Children.Add(StatusGlyph(tracking.Overall, 11).WithMargin(4, 0, 0, 0).Tip(StatusText(tracking)));
        if (m.HasAttachments) icons.Children.Add(Ui.Glyph(Ui.GAttach, 11).Res(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush").WithMargin(4, 0, 0, 0).Tip("Con allegati"));
        if (m.Flags.HasFlag(MailFlags.Flagged)) icons.Children.Add(Ui.Glyph("", 11, new SolidColorBrush(Color.FromRgb(0xE8, 0x8D, 0x14))).WithMargin(4, 0, 0, 0).Tip("Contrassegnato"));
        var date = Ui.Text(Ui.ListDate(m.Date), 12, secondary: !unread);
        if (unread) date.SetResourceReference(TextBlock.ForegroundProperty, "InbooxAccentBrush");
        var line1 = Ui.Columns((from, Ui.Star), (icons, Ui.Auto), (date.WithMargin(8, 0, 0, 0), Ui.Auto));
        var subject = Ui.Text(m.Subject.Length > 0 ? m.Subject : "(senza oggetto)", 13, unread ? FontWeights.SemiBold : FontWeights.Normal);
        var col = Ui.Column(1, line1, subject);
        if (m.Snippet.Length > 0)
        {
            var snippet = Ui.Text(m.Snippet, 13, secondary: true, wrap: true);
            snippet.MaxHeight = 38;
            snippet.TextTrimming = TextTrimming.CharacterEllipsis;
            col.Children.Add(snippet);
        }
        var row = Ui.Columns((dot, Ui.Auto), (col, Ui.Star));
        if (_model.Selection.StartsWith("u:") || _model.SearchText.Length > 0)
        {
            var account = _model.Account(m.AccountId);
            if (account is not null)
            {
                var stripe = new Border { Width = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(8, 2, 0, 2), Background = new SolidColorBrush(Theme.PaletteColor(account.ColorIndex)), ToolTip = account.Name };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(stripe, 2);
                row.Children.Add(stripe);
            }
        }
        Ui.AutomationName(row, $"{(unread ? "Non letto, " : "")}{m.From.Display}, {m.Subject}, {Ui.ListDate(m.Date)}");
        return row;
    }

    // MARK: Comandi

    private void RenderCommands()
    {
        _commands.Children.Clear();
        var none = Ids.Count == 0;
        var inSpace = _model.IsSpaceSelected;
        var inTrash = _model.IsTrashSelected;
        var hasOpened = _model.Opened is not null;
        Button Cmd(string glyph, string tip, Action run, bool enabled = true)
        {
            var b = Ui.IconButton(glyph, tip, run);
            b.IsEnabled = enabled;
            return b;
        }
        void Sep() => _commands.Children.Add(Ui.Divider(true).WithMargin(6, 8, 6, 8));

        _commands.Children.Add(Cmd(Ui.GReply, "Rispondi", () => Compose.Reply(ReplyKind.Reply), hasOpened));
        _commands.Children.Add(Cmd(Ui.GReplyAll, "Rispondi a tutti", () => Compose.Reply(ReplyKind.ReplyAll), hasOpened));
        _commands.Children.Add(Cmd(Ui.GForward, "Inoltra", () => Compose.Reply(ReplyKind.Forward), hasOpened));
        Sep();
        _commands.Children.Add(Cmd(Ui.GArchive, "Archivia", () => _model.Archive(Ids), !none && !inSpace));
        _commands.Children.Add(Cmd(Ui.GDelete, inSpace ? "Rimuovi dallo spazio" : inTrash ? "Elimina definitivamente (Canc)" : "Sposta nel cestino (Canc)", () => _model.Trash(Ids), !none));
        if (inTrash) _commands.Children.Add(Cmd(Ui.GUndo, "Rimetti in Posta in arrivo", () => _model.RestoreFromTrash(Ids), !none));
        var move = Ui.MenuButton(Ui.GMove, "Sposta in una cartella", MoveItems);
        move.IsEnabled = !none && !inSpace;
        _commands.Children.Add(move);
        var space = Ui.MenuButton(Ui.GTag, "Salva in uno spazio", SpaceItems);
        space.IsEnabled = !none;
        _commands.Children.Add(space);
        Sep();
        _commands.Children.Add(Cmd(Ui.GRead, "Segna come letto o non letto", () => _model.ToggleRead(Ids), !none));
        _commands.Children.Add(Cmd(Ui.GFlag, "Contrassegna", () => _model.ToggleFlag(Ids), !none));
        Sep();
        _commands.Children.Add(Cmd(Ui.GRefresh, "Controlla la posta (F5)", _model.Refresh));
    }

    private IEnumerable<object> MoveItems()
    {
        var accounts = _model.Messages.Where(m => Ids.Contains(m.Id)).Select(m => m.AccountId).Distinct().ToList();
        if (accounts.Count != 1) return [new MenuItem { Header = "Seleziona messaggi di un solo account", IsEnabled = false }];
        return _model.FoldersOf(accounts[0]).Select(f => (object)Ui.Item(f.Name, () => _model.Move(Ids, f), Ui.RoleGlyph(f.Role)));
    }

    private IEnumerable<object> SpaceItems()
    {
        if (_model.Spaces.Count == 0) return [new MenuItem { Header = "Nessuno spazio: creane uno con il + nella colonna a sinistra", IsEnabled = false }];
        return _model.Spaces.Select(s => (object)Ui.Item(s.Name, () => _model.AddToSpace(Ids, s), Ui.GTag));
    }

    private ContextMenu ListMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item("Segna come letto / non letto", () => _model.ToggleRead(Ids), Ui.GRead));
        menu.Items.Add(Ui.Item("Contrassegna / togli contrassegno", () => _model.ToggleFlag(Ids), Ui.GFlag));
        menu.Items.Add(new Separator());
        if (!_model.IsSpaceSelected)
        {
            menu.Items.Add(Ui.Item("Archivia", () => _model.Archive(Ids), Ui.GArchive));
            var move = new MenuItem { Header = "Sposta in", Icon = Ui.Glyph(Ui.GMove, 14) };
            foreach (var i in MoveItems()) move.Items.Add(i);
            menu.Items.Add(move);
        }
        var space = new MenuItem { Header = "Salva in uno spazio", Icon = Ui.Glyph(Ui.GTag, 14) };
        foreach (var i in SpaceItems()) space.Items.Add(i);
        menu.Items.Add(space);
        menu.Items.Add(new Separator());
        if (_model.AnyInTrash(Ids))
        {
            menu.Items.Add(Ui.Item("Rimetti in Posta in arrivo", () => _model.RestoreFromTrash(Ids), Ui.GUndo));
            menu.Items.Add(Ui.Item("Elimina definitivamente…", () => _model.Trash(Ids), Ui.GDelete));
        }
        else menu.Items.Add(Ui.Item(_model.IsSpaceSelected ? "Rimuovi dallo spazio" : "Sposta nel cestino", () => _model.Trash(Ids), Ui.GDelete));
        return menu;
    }

    // MARK: Lettura

    private void RenderReader()
    {
        if (_model.Selection == "u:tracked") { _readerHost.Content = TrackedDetail(); return; }
        if (Ids.Count > 1)
            _readerHost.Content = Ui.Empty("", $"{Ids.Count} messaggi selezionati", "Usa i comandi in alto per archiviarli, spostarli o eliminarli insieme.");
        else if (_model.Opened is { } o)
        {
            _reader.Show(o.Parsed, o.Summary.Flags.HasFlag(MailFlags.Flagged), offerReceipt: true);
            _trackingHost.Content = _model.Tracking(o.Parsed.MessageId) is { } t ? TrackingCard(t) : null;
            _readerHost.Content = _readerStack;
        }
        else if (_model.IsLoadingMessage)
            _readerHost.Content = Ui.Column(12, new ProgressBar { IsIndeterminate = true, Width = 200 }, Ui.Caption("Scarico il messaggio…")).WithMargin(0, 0, 0, 0) is var p
                ? Centered(p) : null;
        else
            _readerHost.Content = Ui.Empty(Ui.GMail, "Nessun messaggio selezionato", "Scegli un messaggio dalla lista per leggerlo.");
    }

    private static FrameworkElement Centered(FrameworkElement e)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }

    // MARK: Ricevute dei messaggi inviati

    private static TextBlock StatusGlyph(ReceiptKind? kind, double size)
    {
        var (glyph, color) = kind switch
        {
            ReceiptKind.Read => ("\ue8c3", (Color?)null),
            ReceiptKind.Delivered => ("\ue73e", Color.FromRgb(0x8A, 0x8A, 0x8A)),
            ReceiptKind.Delayed => ("\ue916", Color.FromRgb(0xE8, 0x8D, 0x14)),
            ReceiptKind.Failed => ("\ue7ba", Color.FromRgb(0xD1, 0x34, 0x38)),
            ReceiptKind.Deleted => ("\ue74d", Color.FromRgb(0x8A, 0x8A, 0x8A)),
            _ => ("\ue916", Color.FromRgb(0x8A, 0x8A, 0x8A)),
        };
        var t = Ui.Glyph(glyph, size, color is { } c ? new SolidColorBrush(c) : null);
        if (color is null) t.SetResourceReference(TextBlock.ForegroundProperty, "InbooxAccentBrush");
        return t;
    }

    private static string StatusText(TrackedMessage t)
    {
        var n = t.Recipients.Count;
        if (t.ReadCount == n) return n == 1 ? "Letto" : "Letto da tutti";
        if (t.ReadCount > 0) return $"Letto da {t.ReadCount} su {n}";
        return t.Overall?.Title() ?? "In attesa di ricevuta";
    }

    private FrameworkElement TrackingCard(TrackedMessage t)
    {
        var rows = Ui.Column(6, Ui.Text(t.AskedRead && t.AskedDelivery ? "RICEVUTA DI CONSEGNA E CONFERMA DI LETTURA RICHIESTE"
                                         : t.AskedRead ? "CONFERMA DI LETTURA RICHIESTA" : "RICEVUTA DI CONSEGNA RICHIESTA", 11, FontWeights.SemiBold, secondary: true));
        foreach (var r in t.Recipients)
        {
            var status = t.StatusOf(r);
            var name = _model.Contacts.FirstOrDefault(c => c.Email.Equals(r, StringComparison.OrdinalIgnoreCase))?.Name ?? "";
            var when = status is null ? "In attesa" : $"{status.Kind.Title()} · {Ui.ListDate(status.Date)} {status.Date.ToLocalTime():HH:mm}";
            rows.Children.Add(Ui.Columns((StatusGlyph(status?.Kind, 14).WithMargin(0, 0, 10, 0), Ui.Auto),
                                         (Ui.Text(name.Length > 0 ? $"{name} · {r}" : r, 13), Ui.Star),
                                         (Ui.Text(when, 13, secondary: true).WithMargin(10, 0, 0, 0), Ui.Auto)));
        }
        var card = new Border { Child = rows, Padding = new Thickness(20, 10, 20, 10) };
        card.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush");
        return card;
    }

    private FrameworkElement TrackedList()
    {
        if (_model.Tracked.Count == 0)
            return Ui.Empty(Ui.GRead, "Nessun messaggio tracciato",
                "Quando invii un messaggio chiedendo la conferma di lettura o la ricevuta di consegna (Opzioni nella finestra del messaggio, o Impostazioni › Composizione per farlo sempre), lo trovi qui con il suo stato.");
        var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        foreach (var t in _model.Tracked)
        {
            var line1 = Ui.Columns((Ui.Text(t.Subject.Length > 0 ? t.Subject : "(senza oggetto)", 14, FontWeights.SemiBold), Ui.Star),
                                   (Ui.Text(Ui.ListDate(t.SentAt), 12, secondary: true).WithMargin(8, 0, 0, 0), Ui.Auto));
            var col = Ui.Column(1, line1, Ui.Caption(string.Join(", ", t.Recipients), false), Ui.Text(StatusText(t), 12, secondary: true));
            var row = Ui.Columns((StatusGlyph(t.Overall, 14).WithMargin(0, 3, 10, 0), Ui.Auto), (col, Ui.Star));
            var id = t.Id;
            var menu = new ContextMenu();
            menu.Items.Add(Ui.Item("Smetti di tracciare", () => _model.ForgetTracking(id), Ui.GCancel));
            list.Items.Add(new ListBoxItem { Content = row, Tag = id, Padding = new Thickness(12, 8, 12, 8), ContextMenu = menu });
        }
        list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == _model.TrackedSelection);
        list.SelectionChanged += (_, _) => _model.TrackedSelection = (list.SelectedItem as ListBoxItem)?.Tag as string;
        return list;
    }

    private FrameworkElement TrackedDetail()
    {
        if (_model.TrackedSelection is not { } id || _model.Tracked.FirstOrDefault(t => t.Id == id) is not { } t)
            return Ui.Empty(Ui.GRead, "Scegli un messaggio tracciato", "");
        var account = _model.Account(t.AccountId);
        var head = Ui.Column(4, Ui.Title(t.Subject.Length > 0 ? t.Subject : "(senza oggetto)", 22),
                             Ui.Text($"Inviato {Ui.Stamp(t.SentAt)}{(account is null ? "" : " da " + account.Email)}", 13, secondary: true));
        head.Margin = new Thickness(20);
        var note = Ui.Caption("La conferma di lettura arriva solo se il programma del destinatario la supporta e lui accetta di inviarla: Gmail, iCloud e molte app la ignorano. La ricevuta di consegna dipende dal server di posta.");
        var forget = Ui.Button("Smetti di tracciare", () => _model.ForgetTracking(t.Id), Ui.GCancel);
        forget.HorizontalAlignment = HorizontalAlignment.Left;
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                                  Content = Ui.Column(0, head, TrackingCard(t), note.WithMargin(20, 14, 20, 12), forget.WithMargin(20, 0, 20, 20)) };
    }
}
