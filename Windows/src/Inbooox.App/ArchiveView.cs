using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Inbooox.Core;

namespace Inbooox.App;

/// <summary>Archivio: snapshot dei backup, tutto l'archivio con ricerca, ripristino, esportazione.</summary>
public sealed class ArchiveView : Grid
{
    private const string AllId = "__tutto__";
    private readonly AppModel _model = App.Model;
    private readonly StackPanel _side = new();
    private readonly ListBox _snapshots = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ContentControl _browser = new();
    private string? _selectedId = AllId;
    private bool _loading;

    public ArchiveView()
    {
        _snapshots.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _selectedId = (_snapshots.SelectedItem as ListBoxItem)?.Tag as string;
            RenderBrowser();
        };
        var left = Ui.Rows((_side, Ui.Auto), (_snapshots, Ui.Star));
        var leftPane = new Border { Child = left };
        leftPane.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        Children.Add(Ui.Columns((leftPane, Ui.Px(340)), (Ui.Divider(true), Ui.Px(1)), (_browser, Ui.Star)));
        _model.PropertyChanged += (_, e) => { if (e.PropertyName == "Archive") { RenderSide(); RenderSnapshots(); } };
        RenderSide();
        RenderSnapshots();
        RenderBrowser();
    }

    private void RenderSide()
    {
        _side.Children.Clear();
        var manage = Ui.MenuButton(Ui.GMore, "Gestione dell'archivio", () =>
        {
            var items = new List<object>
            {
                Ui.Item("Rinomina archivio…", () => { if (Ui.Prompt("Rinomina archivio", "Nome", _model.ArchiveName) is { } n) _model.RenameArchive(n); }, Ui.GEdit),
                Ui.Item("Verifica integrità", _model.VerifyArchive, Ui.GShield, !_model.IsVerifying),
                Ui.Item("Backup automatici…", ArchiveDialogs.AutoBackup, Ui.GSync),
                new Separator(),
            };
            var others = _model.Settings.ArchiveRoots.Where(p => p != _model.Settings.BackupRoot).ToList();
            if (others.Count > 0)
            {
                var sw = new MenuItem { Header = "Passa a un altro archivio" };
                foreach (var p in others) sw.Items.Add(Ui.Item(p, () => { _model.SetBackupRoot(p); _selectedId = AllId; RenderBrowser(); }));
                items.Add(sw);
            }
            items.Add(Ui.Item("Collega o crea un archivio…", ChooseLocation, Ui.GFolder, !_model.IsBackingUp));
            items.Add(Ui.Item("Mostra in Esplora file", () => Process.Start(new ProcessStartInfo(_model.Settings.BackupRoot) { UseShellExecute = true }), Ui.GFolder));
            return items;
        });
        var title = Ui.Column(0, Ui.Title(_model.ArchiveName, 20), Ui.Caption($"{(_model.ArchiveCount == 1 ? "1 messaggio" : $"{_model.ArchiveCount} messaggi")} · {Ui.Bytes(_model.ArchiveBytes)}", false));
        _side.Children.Add(Ui.Columns((title, Ui.Star), (manage, Ui.Auto)).WithMargin(16, 14, 8, 4));
        var path = Ui.Row(6, Ui.Glyph("", 12).Res(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush"), Ui.Caption(_model.Settings.BackupRoot, false));
        path.ToolTip = _model.Settings.BackupRoot;
        _side.Children.Add(path.WithMargin(16, 0, 16, 10));
        var newBackup = Ui.Button("Nuovo backup", ArchiveDialogs.NewBackup, Ui.GAdd, primary: true);
        newBackup.IsEnabled = _model.Accounts.Count > 0 && !_model.IsBackingUp;
        newBackup.HorizontalAlignment = HorizontalAlignment.Stretch;
        var import = Ui.MenuButton(Ui.GImport, "Porta nella timeline i backup di un altro archivio Inbooox o posta esportata da altri programmi", () =>
        [
            Ui.Item("Archivio Inbooox…", ImportArchive, Ui.GLibrary, !_model.IsBackingUp),
            Ui.Item("File .eml o .mbox…", Import, Ui.GImport),
        ], "Importa");
        import.HorizontalAlignment = HorizontalAlignment.Stretch;
        var archive = Ui.Button("Archivia", ArchiveDialogs.ArchiveOld, Ui.GArchive);
        archive.ToolTip = "Salva in locale la posta più vecchia: sul server resta dov'è";
        archive.IsEnabled = _model.Accounts.Count > 0 && !_model.IsBackingUp;
        archive.HorizontalAlignment = HorizontalAlignment.Stretch;
        _side.Children.Add(Ui.Column(8, newBackup, Ui.Columns((import, Ui.Star), (archive.WithMargin(8, 0, 0, 0), Ui.Star))).WithMargin(16, 0, 16, 12));

        if (_model.BackupProgress is { } p)
        {
            var bar = new ProgressBar { Height = 4, Margin = new Thickness(0, 6, 0, 6), IsIndeterminate = p.Total == 0, Maximum = Math.Max(1, p.Total), Value = Math.Min(p.Done, p.Total) };
            var card = Ui.Column(2, Ui.Columns((Ui.Text("Operazione in corso", 13, FontWeights.SemiBold), Ui.Star), (Ui.Button("Annulla", _model.CancelBackup), Ui.Auto)),
                                 bar, Ui.Text(p.Folder, 12), Ui.Caption($"{p.Done} di {p.Total} · {p.Downloaded} nuovi scaricati" + (p.Failed > 0 ? $" · {p.Failed} errori" : ""), false));
            var b = new Border { Child = card, Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Margin = new Thickness(12, 0, 12, 12) };
            b.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush");
            _side.Children.Add(b);
        }
        if (_model.IsVerifying) _side.Children.Add(Ui.Row(8, new ProgressBar { IsIndeterminate = true, Width = 60 }, Ui.Caption("Verifico l'archivio…", false)).WithMargin(16, 0, 16, 10));
        else if (_model.LastReport is { } r)
        {
            var ok = r.IsHealthy;
            _side.Children.Add(Ui.Row(8, Ui.Glyph(ok ? Ui.GCheck : Ui.GWarning, 14, new SolidColorBrush(ok ? Color.FromRgb(0x2E, 0xA0, 0x4F) : Color.FromRgb(0xD1, 0x34, 0x38))),
                                      Ui.Text(ok ? $"Integro: {r.Objects} messaggi verificati" : $"{r.Corrupted.Count} danneggiati, {r.Missing} mancanti", 13)).WithMargin(16, 0, 16, 10));
        }
        _side.Children.Add(Ui.Divider());
    }

    private void RenderSnapshots()
    {
        _loading = true;
        _snapshots.Items.Clear();
        var all = Ui.Columns((Ui.Glyph(Ui.GLibrary, 16).Res(TextBlock.ForegroundProperty, "InbooxAccentBrush").WithMargin(0, 0, 10, 0), Ui.Auto),
                             (Ui.Column(0, Ui.Text("Tutto l'archivio", 14, FontWeights.SemiBold), Ui.Caption("Ogni messaggio salvato, con ricerca nel testo", false)), Ui.Star));
        _snapshots.Items.Add(new ListBoxItem { Content = all, Tag = AllId, Padding = new Thickness(12, 8, 12, 8) });
        if (_model.Snapshots.Count == 0)
        {
            _snapshots.Items.Add(new ListBoxItem { Content = Ui.Text("TIMELINE", 11, FontWeights.SemiBold, secondary: true), IsEnabled = false, Padding = new Thickness(12, 12, 12, 2) });
            _snapshots.Items.Add(new ListBoxItem { Content = Ui.Caption("Ancora vuota. Crea un backup o importane uno: ogni punto è una fotografia della posta in quel momento, da sfogliare e ripristinare anche dopo anni."),
                                                   IsEnabled = false, Padding = new Thickness(12, 4, 12, 4) });
        }
        // Timeline: anni, mesi e un punto per ogni backup, dal più recente.
        foreach (var year in _model.Snapshots.OrderByDescending(s => s.CreatedAt).GroupBy(s => s.CreatedAt.ToLocalTime().Year))
        {
            _snapshots.Items.Add(new ListBoxItem { Content = Ui.Text(year.Key.ToString(Ui.It), 15, FontWeights.SemiBold), IsEnabled = false, Padding = new Thickness(12, 14, 12, 2) });
            foreach (var month in year.GroupBy(s => s.CreatedAt.ToLocalTime().Month))
            {
                var name = Ui.It.DateTimeFormat.GetMonthName(month.Key);
                _snapshots.Items.Add(new ListBoxItem { Content = Ui.Text(char.ToUpper(name[0], Ui.It) + name[1..], 12, FontWeights.SemiBold, secondary: true),
                                                       IsEnabled = false, Padding = new Thickness(38, 6, 12, 2) });
                var items = month.ToList();
                for (var i = 0; i < items.Count; i++)
                    _snapshots.Items.Add(new ListBoxItem { Content = TimelineRow(items[i], i == 0, i == items.Count - 1), Tag = items[i].Id, Padding = new Thickness(12, 0, 12, 0) });
            }
        }
        if (_selectedId is not null && _selectedId != AllId && _model.Snapshots.All(s => s.Id != _selectedId)) _selectedId = AllId;
        _snapshots.SelectedItem = _snapshots.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string?)i.Tag == _selectedId);
        _loading = false;
        RenderBrowser();
    }

    private static readonly Color ImportColor = Color.FromRgb(0x0F, 0x6C, 0xBD), ArchiveColor = Color.FromRgb(0x87, 0x64, 0xB8), AutoColor = Color.FromRgb(0x8A, 0x8A, 0x8A);

    /// <summary>Un punto della timeline: un backup, un'archiviazione o un'importazione, con il giorno e quanto ha portato.</summary>
    private static FrameworkElement TimelineRow(SnapshotInfo s, bool first, bool last)
    {
        var (glyph, label, color) = s.ImportedFrom is { } from ? (Ui.GLibrary, "Da " + from, (Color?)ImportColor)
            : s.IsImport ? (Ui.GImport, "Importazione", ImportColor)
            : s.IsArchival == true ? (Ui.GArchive, "Archiviazione", ArchiveColor)
            : s.IsAutomatic == true ? (Ui.GSync, "Automatico", AutoColor)
            : ("\ue722", "Backup", (Color?)null);
        Brush brush = color is { } c ? new SolidColorBrush(c) : (Brush)Application.Current.FindResource("InbooxAccentBrush");
        var line = new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80));
        var rail = new Grid { Width = 16 };
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        rail.RowDefinitions.Add(new RowDefinition { Height = Ui.Star });
        var top = new Border { Width = 2, Background = first ? Brushes.Transparent : line };
        var bottom = new Border { Width = 2, Background = last ? Brushes.Transparent : line };
        Grid.SetRow(bottom, 1);
        var dot = new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = brush, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0), StrokeThickness = 2 };
        dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "LayerFillColorDefaultBrush");
        Grid.SetRowSpan(dot, 2);
        rail.Children.Add(top);
        rail.Children.Add(bottom);
        rail.Children.Add(dot);

        var badge = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                                 Child = Ui.Row(4, Ui.Glyph(glyph, 10, brush), Ui.Text(label, 11, FontWeights.SemiBold).Res(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush")) };
        badge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80));
        var when = s.CreatedAt.ToLocalTime().ToString("ddd d MMM, HH:mm", Ui.It);
        var info = Ui.Column(1, Ui.Row(0, Ui.Text(when, 14, FontWeights.SemiBold), badge),
                             Ui.Caption(s.Note.Length > 0 ? s.Note : s.Summary, false),
                             Ui.Caption($"{s.MessageCount.ToString("N0", Ui.It)} messaggi · +{s.NewObjects.ToString("N0", Ui.It)} nuovi · {Ui.Bytes(s.TotalBytes)}", false));
        info.Margin = new Thickness(10, 6, 0, 6);
        var row = Ui.Columns((rail, Ui.Px(16)), (info, Ui.Star));
        System.Windows.Automation.AutomationProperties.SetName(row, $"{when}, {label}, {s.MessageCount} messaggi");
        return row;
    }

    private void RenderBrowser()
    {
        if (_selectedId == AllId) _browser.Content = new SnapshotBrowser(null);
        else if (_model.Snapshots.FirstOrDefault(s => s.Id == _selectedId) is { } info) _browser.Content = new SnapshotBrowser(info);
        else _browser.Content = Ui.Empty(Ui.GLibrary, "Scegli cosa sfogliare", "");
    }

    private void ChooseLocation()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Scegli un archivio Inbooox esistente (anche creato su Mac o su un disco esterno) oppure una cartella vuota" };
        if (d.ShowDialog() == true) { _model.SetBackupRoot(d.FolderName); _selectedId = AllId; RenderBrowser(); }
    }

    private void ImportArchive()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Scegli un archivio Inbooox (da un altro disco, un altro PC o dalla versione Mac): i suoi backup entrano nella timeline" };
        if (d.ShowDialog() == true) _model.ImportArchive(d.FolderName);
    }

    private void Import()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "Posta (*.eml;*.mbox)|*.eml;*.mbox|Tutti i file|*.*", Title = "Scegli file .eml o .mbox da portare nell'archivio" };
        if (d.ShowDialog() == true) _model.ImportMail(d.FileNames);
    }
}

/// <summary>Sfoglia uno snapshot o tutto l'archivio: elenco, anteprima, confronto con il server, ripristino ed esportazione.</summary>
public sealed class SnapshotBrowser : Grid
{
    private readonly AppModel _model = App.Model;
    private readonly SnapshotInfo? _info;
    private List<SnapshotEntry>? _entries;
    private HashSet<string>? _missing;
    private readonly TextBox _search = Ui.Field();
    private readonly ComboBox _folder = new() { MinWidth = 220 };
    private readonly CheckBox _onlyMissing = new() { Content = "Solo mancanti sul server", Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = Ui.Caption("", false);
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly MessageView _preview = new();
    private readonly ContentControl _previewHost = new();
    private readonly ContentControl _listHost = new();
    private readonly Button _compare;
    private CancellationTokenSource? _searchCts;

    public SnapshotBrowser(SnapshotInfo? info)
    {
        _info = info;
        _search.ToolTip = info is null ? "Cerca in tutto il testo dei messaggi" : "Cerca per oggetto o mittente";
        Ui.AutomationName(_search, (string)_search.ToolTip);
        _search.Width = 300;
        _compare = Ui.Button("Confronta con il server", Compare, Ui.GCompare);
        _compare.ToolTip = "Trova i messaggi che oggi sul server non ci sono più";
        var export = Ui.MenuButton(Ui.GExport, "Esporta", () =>
        [
            Ui.Item("Come file .eml in una cartella…", () => Export(false)),
            Ui.Item("Come unico file .mbox…", () => Export(true)),
        ], "Esporta");
        var restore = Ui.Button("Ripristina…", () => ArchiveDialogs.Restore(Target(), _info?.CreatedAt), Ui.GUndo, primary: true);
        var actions = Ui.Row(8, _compare, export, restore);
        if (info is not null)
            actions.Children.Add(Ui.IconButton(Ui.GDelete, "Elimina questo snapshot", () =>
            {
                if (Ui.Confirm("Eliminare questo snapshot?", "I messaggi salvati solo in questo snapshot verranno rimossi dall'archivio. La posta sul server non viene toccata.", "Elimina"))
                    _model.DeleteSnapshot(info);
            }));
        var subtitle = info is null ? "Tutti i messaggi salvati, sempre consultabili anche senza connessione"
                                    : string.Join(" · ", new[] { info.Note, info.Summary, string.Join(", ", info.Accounts) }.Where(s => s.Length > 0));
        var header = Ui.Columns((Ui.Column(0, Ui.Title(info is null ? "Tutto l'archivio" : Ui.Stamp(info.CreatedAt), 20), Ui.Caption(subtitle, false)), Ui.Star), (actions, Ui.Auto));
        header.Margin = new Thickness(20, 12, 16, 8);
        var filters = Ui.Columns((Ui.Row(10, _search, _folder, _onlyMissing), Ui.Star), (_count, Ui.Auto));
        filters.Margin = new Thickness(20, 0, 16, 10);
        var stack = Ui.Column(0, header, filters);
        if (info is { Warnings.Count: > 0 })
            stack.Children.Add(Ui.Row(6, Ui.Glyph(Ui.GWarning, 12, Brushes.DarkOrange), Ui.Caption(string.Join(" — ", info.Warnings.Take(2)))).WithMargin(20, 0, 16, 8));

        _search.TextChanged += async (_, _) =>
        {
            if (_info is not null) { RenderList(); return; }
            _searchCts?.Cancel();
            var cts = _searchCts = new CancellationTokenSource();
            try { await Task.Delay(250, cts.Token); } catch { return; }
            _entries = await _model.ArchiveEntriesAsync(_search.Text);
            if (!cts.IsCancellationRequested) { RenderFolders(); RenderList(); }
        };
        _folder.SelectionChanged += (_, _) => RenderList();
        _onlyMissing.Click += (_, _) => RenderList();
        _list.SelectionChanged += (_, _) => RenderPreview();

        var listPane = new Border { Child = _listHost, MinWidth = 340 };
        var splitter = new GridSplitter { Width = 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        splitter.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
        var split = Ui.Columns((listPane, new GridLength(2, GridUnitType.Star)), (splitter, Ui.Px(1)), (_previewHost, new GridLength(3, GridUnitType.Star)));
        Children.Add(Ui.Rows((stack, Ui.Auto), (Ui.Divider(), Ui.Auto), (split, Ui.Star)));
        _listHost.Content = Ui.Column(8, new ProgressBar { IsIndeterminate = true, Width = 160 }, Ui.Caption("Carico…")).WithMargin(0, 60, 0, 0);
        RenderPreview();
        Loaded += async (_, _) =>
        {
            if (_entries is not null) return;
            _entries = info is null ? await _model.ArchiveEntriesAsync("") : (await _model.LoadSnapshotAsync(info.Id))?.Entries ?? [];
            RenderFolders();
            RenderList();
        };
    }

    private void RenderFolders()
    {
        var current = (_folder.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        _folder.Items.Clear();
        _folder.Items.Add(new ComboBoxItem { Content = $"Tutte le cartelle ({_entries?.Count ?? 0})", Tag = "" });
        foreach (var g in (_entries ?? []).GroupBy(e => e.FolderKey).Select(g => (Key: g.Key, Name: $"{g.First().AccountName} › {g.First().FolderName}", Count: g.Count())).OrderBy(g => g.Name))
            _folder.Items.Add(new ComboBoxItem { Content = $"{g.Name} ({g.Count})", Tag = g.Key });
        _folder.SelectedItem = _folder.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? _folder.Items[0];
    }

    private List<SnapshotEntry> Filtered()
    {
        var folderKey = (_folder.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var q = _info is null ? "" : _search.Text.Trim().ToLowerInvariant();
        return (_entries ?? []).Where(e =>
            (folderKey.Length == 0 || e.FolderKey == folderKey) &&
            (_onlyMissing.IsChecked != true || _missing is null || _missing.Contains(e.Id)) &&
            (q.Length == 0 || e.Subject.ToLowerInvariant().Contains(q) || e.FromName.ToLowerInvariant().Contains(q) || e.FromEmail.ToLowerInvariant().Contains(q)))
            .OrderByDescending(e => e.Date).ToList();
    }

    /// <summary>Ciò su cui agiscono Ripristina ed Esporta: la selezione, oppure tutto ciò che è visibile.</summary>
    private List<SnapshotEntry> Target()
    {
        var visible = Filtered();
        var selected = _list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag).OfType<SnapshotEntry>().ToList();
        return selected.Count > 0 ? selected : visible;
    }

    private void RenderList()
    {
        var rows = Filtered();
        _count.Text = rows.Count == 1 ? "1 messaggio" : $"{rows.Count} messaggi";
        if (rows.Count == 0)
        {
            _listHost.Content = Ui.Empty(_search.Text.Length > 0 ? Ui.GSearch : Ui.GLibrary, _search.Text.Length > 0 ? "Nessun risultato" : "Archivio vuoto",
                                         _search.Text.Length > 0 ? "Prova con altre parole." : "Crea un backup per iniziare a conservare la tua posta.");
            return;
        }
        _list.Items.Clear();
        foreach (var e in rows.Take(3000))
        {
            var missing = _missing?.Contains(e.Id) == true;
            var line1 = Ui.Columns((Ui.Text(e.FromName.Length > 0 ? e.FromName : e.FromEmail, 14, FontWeights.SemiBold), Ui.Star),
                                   (missing ? Ui.Text("non più sul server", 11, FontWeights.SemiBold).Res(TextBlock.ForegroundProperty, "InbooxAccentBrush").WithMargin(6, 0, 6, 0) : new TextBlock(), Ui.Auto),
                                   (e.HasAttachments ? Ui.Glyph(Ui.GAttach, 11).WithMargin(4, 0, 4, 0) : new TextBlock(), Ui.Auto),
                                   (Ui.Text(Ui.ListDate(e.Date), 12, secondary: true), Ui.Auto));
            var col = Ui.Column(1, line1, Ui.Text(e.Subject.Length > 0 ? e.Subject : "(senza oggetto)", 13), Ui.Caption($"{e.FolderName} · {Ui.Bytes(e.Size)}", false));
            _list.Items.Add(new ListBoxItem { Content = col, Tag = e, Padding = new Thickness(12, 7, 12, 7), HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        _listHost.Content = _list;
    }

    private void RenderPreview()
    {
        var selected = _list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag).OfType<SnapshotEntry>().ToList();
        if (selected.Count == 1 && _model.SnapshotMessage(selected[0]) is { } parsed)
        {
            _preview.Show(parsed, selected[0].Flags.HasFlag(MailFlags.Flagged));
            _previewHost.Content = _preview;
        }
        else _previewHost.Content = Ui.Empty(Ui.GMail, selected.Count > 1 ? $"{selected.Count} messaggi selezionati" : "Anteprima", selected.Count > 1 ? "" : "Seleziona un messaggio per vederlo.");
    }

    private async void Compare()
    {
        if (_entries is null) return;
        _compare.IsEnabled = false;
        try
        {
            _missing = await _model.MissingOnServerAsync(_entries.Where(e => e.AccountId != "import").ToList());
            _onlyMissing.Visibility = Visibility.Visible;
            _onlyMissing.IsChecked = _missing.Count > 0;
            _model.Say(_missing.Count == 0 ? "Tutti questi messaggi sono ancora sul server." : $"{_missing.Count} messaggi non sono più sul server: li trovi qui, pronti da ripristinare.");
            RenderList();
        }
        catch (Exception e) { _model.Report(e); }
        finally { _compare.IsEnabled = true; }
    }

    private void Export(bool mbox)
    {
        var entries = Target();
        if (mbox)
        {
            var d = new Microsoft.Win32.SaveFileDialog { FileName = $"Inbooox {_info?.Id ?? "archivio"}.mbox", Filter = "Mbox (*.mbox)|*.mbox" };
            if (d.ShowDialog() == true) _model.ExportEntries(entries, true, d.FileName);
        }
        else
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Title = "Scegli dove esportare i file .eml" };
            if (d.ShowDialog() == true) _model.ExportEntries(entries, false, d.FolderName);
        }
    }
}

public static class ArchiveDialogs
{
    private static AppModel Model => App.Model;

    private static FrameworkElement FolderChecklist(HashSet<string> chosen, Func<Account, IEnumerable<Folder>> folders)
    {
        var panel = new StackPanel();
        foreach (var account in Model.Accounts)
        {
            var list = folders(account).ToList();
            if (list.Count == 0) continue;
            var boxes = new List<CheckBox>();
            var all = Ui.Button("Tutte", () => boxes.ForEach(b => b.IsChecked = true));
            var none = Ui.Button("Nessuna", () => boxes.ForEach(b => b.IsChecked = false));
            all.Padding = none.Padding = new Thickness(8, 2, 8, 2);
            all.MinHeight = none.MinHeight = 24;
            panel.Children.Add(Ui.Columns((Ui.Row(6, Ui.Dot(Theme.PaletteColor(account.ColorIndex)), Ui.Text(account.Name, 13, FontWeights.SemiBold)), Ui.Star),
                                          (Ui.Row(4, all, none), Ui.Auto)).WithMargin(0, 8, 0, 4));
            foreach (var f in list)
            {
                var box = new CheckBox { Content = Ui.Columns((Ui.Row(8, Ui.Glyph(Ui.RoleGlyph(f.Role), 13), Ui.Text(f.Name, 13)), Ui.Star),
                                                              (Ui.Caption(f.Total > 0 ? f.Total.ToString() : "", false), Ui.Auto)),
                                         IsChecked = chosen.Contains(f.Id), Margin = new Thickness(4, 2, 0, 2), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                box.Checked += (_, _) => chosen.Add(f.Id);
                box.Unchecked += (_, _) => chosen.Remove(f.Id);
                boxes.Add(box);
                panel.Children.Add(box);
            }
        }
        var frame = new Border { Child = Ui.Scroll(panel), Height = 300, Padding = new Thickness(10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return frame;
    }

    public static void NewBackup()
    {
        var chosen = Model.DefaultBackupFolders().Select(f => f.Id).ToHashSet();
        var since = new DatePicker { SelectedDate = DateTime.Today.AddYears(-1), IsEnabled = false };
        var before = new DatePicker { SelectedDate = DateTime.Today, IsEnabled = false };
        var useSince = new CheckBox { Content = "Dal", Width = 80, VerticalAlignment = VerticalAlignment.Center };
        var useBefore = new CheckBox { Content = "Fino al", Width = 80, VerticalAlignment = VerticalAlignment.Center };
        useSince.Click += (_, _) => since.IsEnabled = useSince.IsChecked == true;
        useBefore.Click += (_, _) => before.IsEnabled = useBefore.IsChecked == true;
        void Preset(int? s, int? b)
        {
            useSince.IsChecked = since.IsEnabled = s is not null;
            useBefore.IsChecked = before.IsEnabled = b is not null;
            if (s is { } sy) since.SelectedDate = DateTime.Today.AddYears(-sy);
            if (b is { } by) before.SelectedDate = DateTime.Today.AddYears(-by);
        }
        var presets = Ui.MenuButton(Ui.GCalendar, "Scorciatoie per il periodo", () =>
        [
            Ui.Item("Tutta la posta", () => Preset(null, null)), Ui.Item("Solo l'ultimo anno", () => Preset(1, null)),
            Ui.Item("Più vecchia di 1 anno", () => Preset(null, 1)), Ui.Item("Più vecchia di 3 anni", () => Preset(null, 3)),
        ], "Scorciatoie");
        var flagged = new CheckBox { Content = "Solo i messaggi contrassegnati" };
        var unread = new CheckBox { Content = "Solo i messaggi non letti" };
        var limit = new CheckBox { Content = "Salta i messaggi più grandi di", VerticalAlignment = VerticalAlignment.Center };
        var limitMb = Ui.Field("25");
        limitMb.Width = 60;
        var note = Ui.Field(placeholder: "Es. \"Prima di svuotare la casella\"");
        var right = Ui.Column(10,
            Ui.Columns((Ui.Text("Periodo", 14, FontWeights.SemiBold), Ui.Star), (presets, Ui.Auto)),
            Ui.Row(8, useSince, since), Ui.Row(8, useBefore, before),
            Ui.Text("Filtri", 14, FontWeights.SemiBold).WithMargin(0, 8, 0, 0), flagged, unread, Ui.Row(8, limit, limitMb, Ui.Text("MB", 13)),
            Ui.Labeled("Nota", note),
            Ui.Caption("Vengono scaricati solo i messaggi non ancora presenti nell'archivio. La posta sul server non viene modificata."));
        var left = Ui.Column(4, Ui.Text("Cosa salvare", 14, FontWeights.SemiBold), FolderChecklist(chosen, a => Model.FoldersOf(a.Id)));
        Window? w = null;
        var start = Ui.Button("Avvia backup", () =>
        {
            if (chosen.Count == 0) { Model.Say("Scegli almeno una cartella.", true); return; }
            Model.StartBackup(new BackupOptions
            {
                FolderIds = chosen.ToList(),
                Since = useSince.IsChecked == true ? since.SelectedDate : null,
                Before = useBefore.IsChecked == true ? before.SelectedDate : null,
                OnlyFlagged = flagged.IsChecked == true, OnlyUnread = unread.IsChecked == true,
                MaxSizeMb = limit.IsChecked == true && int.TryParse(limitMb.Text, out var mb) ? Math.Max(1, mb) : null,
                Note = note.Text.Trim(),
            });
            w!.Close();
        }, Ui.GDownload, primary: true);
        start.IsDefault = true;
        w = Ui.Dialog("Nuovo backup", Ui.Column(12, Ui.Title("Nuovo backup"),
            Ui.Columns((left.WithMargin(0, 0, 20, 0), Ui.Star), (right, Ui.Star)),
            Ui.Buttons(Ui.Button("Annulla", () => w!.Close()), start)), 760);
        w.ShowDialog();
    }

    public static void ArchiveOld()
    {
        var years = new ComboBox { Width = 140 };
        foreach (var y in new[] { 1, 2, 3, 5, 10 }) years.Items.Add(new ComboBoxItem { Content = y == 1 ? "1 anno" : $"{y} anni", Tag = y });
        years.SelectedIndex = 1;
        IEnumerable<Folder> Eligible(Account a) => Model.FoldersOf(a.Id).Where(f => f.Role is not (FolderRole.Trash or FolderRole.Spam or FolderRole.Drafts or FolderRole.Starred)
                                                                                    && !(a.Kind == AccountKind.Gmail && f.Role == FolderRole.Archive));
        var chosen = Model.Accounts.SelectMany(Eligible).Where(f => f.Role is FolderRole.Inbox or FolderRole.Sent).Select(f => f.Id).ToHashSet();
        DateTime Cutoff() => DateTime.Today.AddYears(-((int?)(years.SelectedItem as ComboBoxItem)?.Tag ?? 2));
        Window? w = null;
        var go = Ui.Button("Archivia", () =>
        {
            var y = (int?)(years.SelectedItem as ComboBoxItem)?.Tag ?? 2;
            Model.ArchiveOldMail(chosen, Cutoff(), "Posta più vecchia di " + (y == 1 ? "1 anno" : $"{y} anni"));
            w!.Close();
        }, Ui.GArchive, primary: true);
        w = Ui.Dialog("Archivia posta vecchia", Ui.Column(12, Ui.Title("Archivia posta vecchia"),
            Ui.Text("I messaggi più vecchi vengono salvati nell'archivio locale e verificati uno per uno. Sul server restano dove sono: avrai sempre una doppia copia, consultabile e ripristinabile anche da qui.", 14, secondary: true, wrap: true),
            Ui.Row(10, Ui.Text("Archivia i messaggi più vecchi di", 14), years),
            FolderChecklist(chosen, Eligible),
            Ui.Row(8, Ui.Glyph(Ui.GShield, 14), Ui.Text("Nessun messaggio viene eliminato o spostato sul server.", 13, secondary: true)),
            Ui.Buttons(Ui.Button("Annulla", () => w!.Close()), go)), 600);
        w.ShowDialog();
    }

    public static void AutoBackup()
    {
        var s = Model.Settings;
        var frequency = new ComboBox { Width = 180 };
        foreach (var (key, label) in new[] { ("off", "Mai"), ("daily", "Ogni giorno"), ("weekly", "Ogni settimana") })
            frequency.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        frequency.SelectedItem = frequency.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.AutoBackupInterval) ?? frequency.Items[0];
        var keep = Ui.Field(s.AutoBackupKeep.ToString());
        keep.Width = 60;
        Window? w = null;
        var done = Ui.Button("Fine", () =>
        {
            s.AutoBackupInterval = (string)((ComboBoxItem)frequency.SelectedItem).Tag;
            if (int.TryParse(keep.Text, out var k)) s.AutoBackupKeep = Math.Clamp(k, 1, 60);
            s.Save();
            w!.Close();
        }, primary: true);
        done.IsDefault = true;
        w = Ui.Dialog("Backup automatici", Ui.Column(14, Ui.Title("Backup automatici"),
            Ui.Labeled("Frequenza", frequency),
            Ui.Row(8, Ui.Text("Conserva gli ultimi", 14), keep, Ui.Text("snapshot automatici", 14)),
            Ui.Caption("Vengono salvate tutte le cartelle tranne spam e cestino. I backup partono mentre Inbooox è aperto; gli snapshot manuali e le archiviazioni non vengono mai eliminati in automatico."),
            Ui.Buttons(done)), 480);
        w.ShowDialog();
    }

    public static void Restore(List<SnapshotEntry> entries, DateTime? snapshotDate)
    {
        if (entries.Count == 0 || Model.Accounts.Count == 0) return;
        var account = new ComboBox { MinWidth = 320 };
        foreach (var a in Model.Accounts) account.Items.Add(new ComboBoxItem { Content = $"{a.Name} · {a.Email}", Tag = a.Id });
        var first = entries[0];
        var original = Model.Account(first.AccountId) ?? Model.Accounts.FirstOrDefault(a => a.Email.Equals(first.AccountEmail, StringComparison.OrdinalIgnoreCase)) ?? Model.Accounts[0];
        account.SelectedItem = account.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == original.Id);
        var folder = new ComboBox { MinWidth = 320 };
        var hint = Ui.Caption("");
        void LoadFolders()
        {
            folder.Items.Clear();
            folder.Items.Add(new ComboBoxItem { Content = "Le cartelle originali", Tag = "" });
            foreach (var f in Model.FoldersOf((string)((ComboBoxItem)account.SelectedItem).Tag)) folder.Items.Add(new ComboBoxItem { Content = f.Name, Tag = f.Id });
            folder.SelectedIndex = 0;
        }
        folder.SelectionChanged += (_, _) => hint.Text = folder.SelectedIndex <= 0
            ? "Ogni messaggio torna nella cartella in cui si trovava. Le cartelle che non esistono più vengono ricreate."
            : "Tutti i messaggi finiscono nella cartella scelta.";
        account.SelectionChanged += (_, _) => LoadFolders();
        LoadFolders();
        var skip = new CheckBox { Content = "Salta i messaggi già presenti sul server", IsChecked = true };
        var progress = new ProgressBar { Height = 4, Visibility = Visibility.Collapsed };
        Window? w = null;
        Button? go = null;
        go = Ui.Button("Ripristina", async () =>
        {
            var target = Model.Account((string)((ComboBoxItem)account.SelectedItem).Tag);
            if (target is null) return;
            var folderId = (string)((ComboBoxItem)folder.SelectedItem).Tag;
            go!.IsEnabled = false;
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            await Model.RestoreAsync(entries, target, folderId.Length == 0 ? null : Model.Folder(folderId), skip.IsChecked == true);
            w!.Close();
        }, Ui.GUndo, primary: true);
        go.IsDefault = true;
        w = Ui.Dialog("Ripristina dal backup", Ui.Column(14, Ui.Title("Ripristina dal backup"),
            Ui.Text($"{entries.Count} messaggi {(snapshotDate is { } d ? "dallo snapshot del " + Ui.Stamp(d) : "dall'archivio")} verranno ricaricati sul server, con data e contrassegni originali.", 14, secondary: true, wrap: true),
            Ui.Labeled("Account di destinazione", account), Ui.Labeled("Cartella", folder), hint, skip, progress,
            Ui.Buttons(Ui.Button("Annulla", () => w!.Close()), go)), 540);
        w.ShowDialog();
    }
}
