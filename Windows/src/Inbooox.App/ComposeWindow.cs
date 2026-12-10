using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Inbooox.Core;

namespace Inbooox.App;

public static class Compose
{
    public static void New(string to = "")
    {
        if (App.Model.NewDraft(to) is { } d) new ComposeWindow(d).Show();
    }

    public static void Reply(ReplyKind kind)
    {
        if (App.Model.ReplyDraft(kind) is { } d) new ComposeWindow(d).Show();
    }
}

/// <summary>Campo destinatari con suggerimenti dai contatti.</summary>
public sealed class AddressBox : Grid
{
    public TextBox Box { get; } = Ui.Field();
    private readonly Popup _popup = new() { StaysOpen = false, Placement = PlacementMode.Bottom, AllowsTransparency = true };
    private readonly ListBox _suggestions = new() { MaxHeight = 220, MinWidth = 320 };

    public AddressBox(string text)
    {
        Box.Text = text;
        Box.BorderThickness = new Thickness(0);
        Box.Background = Brushes.Transparent;
        _popup.PlacementTarget = Box;
        var frame = new Border { Child = _suggestions, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
        frame.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorTertiaryBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        _popup.Child = frame;
        Children.Add(Box);
        Children.Add(_popup);
        Box.TextChanged += (_, _) => Suggest();
        Box.PreviewKeyDown += (_, e) =>
        {
            if (!_popup.IsOpen) return;
            if (e.Key == Key.Down) { _suggestions.SelectedIndex = Math.Min(_suggestions.Items.Count - 1, _suggestions.SelectedIndex + 1); e.Handled = true; }
            if (e.Key == Key.Up) { _suggestions.SelectedIndex = Math.Max(0, _suggestions.SelectedIndex - 1); e.Handled = true; }
            if (e.Key is Key.Enter or Key.Tab && _suggestions.SelectedItem is ListBoxItem { Tag: Contact c }) { Pick(c); e.Handled = true; }
            if (e.Key == Key.Escape) _popup.IsOpen = false;
        };
        _suggestions.PreviewMouseLeftButtonUp += (_, _) => { if (_suggestions.SelectedItem is ListBoxItem { Tag: Contact c }) Pick(c); };
    }

    private string Token => Box.Text.Split(',').Last().Trim();

    private void Suggest()
    {
        var token = Token;
        _suggestions.Items.Clear();
        if (token.Length < 2 || token.Contains('>')) { _popup.IsOpen = false; return; }
        foreach (var c in App.Model.Store.SuggestContacts(token).Where(c => c.Email.Length > 0 && !c.Email.Equals(token, StringComparison.OrdinalIgnoreCase)))
            _suggestions.Items.Add(new ListBoxItem { Tag = c, Content = Ui.Row(8, Ui.Avatar(c.Display, c.Email, 24), Ui.Text(c.Name.Length > 0 ? $"{c.Name} · {c.Email}" : c.Email, 13)) });
        _popup.IsOpen = _suggestions.Items.Count > 0;
        if (_popup.IsOpen) _suggestions.SelectedIndex = 0;
    }

    private void Pick(Contact c)
    {
        var parts = Box.Text.Split(',').Select(p => p.Trim()).ToList();
        parts.RemoveAt(parts.Count - 1);
        parts.Add(new EmailAddress(c.Name, c.Email).Full);
        Box.Text = string.Join(", ", parts) + ", ";
        Box.CaretIndex = Box.Text.Length;
        _popup.IsOpen = false;
        Box.Focus();
    }
}

/// <summary>Finestra per scrivere un messaggio.</summary>
public sealed class ComposeWindow : Window
{
    private readonly AppModel _model = App.Model;
    private readonly ComposeDraft _d;
    private readonly ComboBox _from = new() { MinWidth = 260 };
    private readonly ComboBox _signature = new() { MinWidth = 140 };
    private readonly AddressBox _to, _cc, _bcc;
    private readonly TextBox _subject = Ui.Field();
    private readonly TextBox _body = Ui.Field(multiline: true);
    private readonly WrapPanel _attachments = new() { Margin = new Thickness(16, 4, 16, 8) };
    private readonly WrapPanel _tags = new() { Margin = new Thickness(72, 0, 16, 6) };
    private readonly StackPanel _copies = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _error = Ui.Text("", 13, wrap: true);
    private readonly HtmlPreview _preview = new();
    private readonly HtmlPreview _signaturePreview = new() { Height = 84 };
    private readonly Grid _bodyArea = new();
    private readonly Border _signatureStrip = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _signatureName = Ui.Text("", 12, FontWeights.SemiBold);
    private readonly FontFamily _textFont;
    private readonly Button _send;
    private bool _busy;
    private bool _loadingSignature;

    public ComposeWindow(ComposeDraft draft)
    {
        _d = draft;
        Title = string.IsNullOrWhiteSpace(draft.Subject) ? "Nuovo messaggio" : draft.Subject;
        Width = 780; Height = 680; MinWidth = 560; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = Application.Current.MainWindow;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Inbooox.png")); } catch { }
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Loaded += (_, _) => { Native.ApplyWindowTheme(this); (_d.To.Length == 0 ? _to.Box : _body).Focus(); _body.CaretIndex = 0; };

        _to = new AddressBox(draft.To);
        _cc = new AddressBox(draft.Cc);
        _bcc = new AddressBox(draft.Bcc);
        if (draft.Cc.Length > 0 || draft.Bcc.Length > 0) _copies.Visibility = Visibility.Visible;

        foreach (var a in _model.Accounts) _from.Items.Add(new ComboBoxItem { Content = $"{a.Name} · {a.Email}", Tag = a.Id });
        _from.SelectedItem = _from.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == draft.AccountId);
        _from.SelectionChanged += (_, _) =>
        {
            if (_from.SelectedItem is not ComboBoxItem { Tag: string id } || id == _d.AccountId) return;
            CollectBody();
            _d.AccountId = id;
            // Cambiando casella mittente si passa alla sua firma predefinita.
            _model.ApplySignature(_model.DefaultSignatureIds.GetValueOrDefault(id), _d);
            _body.Text = _d.Body;
            LoadSignatures();
            UpdatePreviews();
        };
        Ui.AutomationName(_from, "Da");
        _signature.SelectionChanged += (_, _) =>
        {
            if (_loadingSignature || _signature.SelectedItem is not ComboBoxItem item) return;
            CollectBody();
            _model.ApplySignature(item.Tag as string, _d);
            _body.Text = _d.Body;
            UpdatePreviews();
        };
        Ui.AutomationName(_signature, "Firma");
        LoadSignatures();

        _subject.Text = draft.Subject;
        _subject.BorderThickness = new Thickness(0);
        _subject.Background = Brushes.Transparent;
        _subject.FontWeight = FontWeights.SemiBold;
        _subject.TextChanged += (_, _) => Title = _subject.Text.Trim().Length > 0 ? _subject.Text : "Nuovo messaggio";
        _body.Text = draft.Body;
        _body.BorderThickness = new Thickness(0);
        _body.Background = Brushes.Transparent;
        _body.FontSize = 14;
        _body.Padding = new Thickness(12, 10, 12, 10);
        _textFont = _body.FontFamily;
        _body.TextChanged += (_, _) => { CollectBody(); UpdatePreviews(); };
        Ui.AutomationName(_body, "Testo del messaggio");
        _error.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));

        _send = Ui.Button("Invia", () => _ = RunAsync(_model.SendAsync), Ui.GSend, primary: true);
        _send.ToolTip = "Invia (Ctrl+Invio)";
        var commands = Ui.Row(4, _send.WithMargin(0, 0, 8, 0),
                              Ui.IconButton(Ui.GAttach, "Allega file", Attach),
                              Ui.IconButton(Ui.GImage, "Inserisci un'immagine nel testo (il messaggio passa in HTML)", InsertImage),
                              Ui.MenuButton(Ui.GOptions, "Formato, priorità e ricevute", OptionItems),
                              Ui.IconButton(Ui.GSave, "Salva nelle bozze", () => _ = RunAsync(_model.SaveDraftAsync)));
        commands.Margin = new Thickness(16, 12, 16, 12);

        var copiesToggle = Ui.Button("Cc e Ccn", () => _copies.Visibility = _copies.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
        copiesToggle.Background = Brushes.Transparent;
        copiesToggle.BorderThickness = new Thickness(0);
        var fromRow = Ui.Columns((Label("Da"), Ui.Px(64)), (_from, Ui.Auto), (new Border(), Ui.Star),
                                 (Ui.Text("Firma", 13, secondary: true).WithMargin(0, 0, 8, 0), Ui.Auto), (_signature, Ui.Auto), (copiesToggle.WithMargin(8, 0, 0, 0), Ui.Auto));
        _copies.Children.Add(FieldRow("Cc", _cc));
        _copies.Children.Add(Ui.Divider());
        _copies.Children.Add(FieldRow("Ccn", _bcc));
        _copies.Children.Add(Ui.Divider());
        var fields = Ui.Column(0, fromRow.WithMargin(0, 6, 0, 6), Ui.Divider(), FieldRow("A", _to), Ui.Divider(), _copies,
                               FieldRow("Oggetto", _subject), Ui.Divider(), _tags);
        fields.Margin = new Thickness(16, 0, 16, 0);

        _bodyArea.ColumnDefinitions.Add(new ColumnDefinition { Width = Ui.Star });
        _bodyArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _bodyArea.Children.Add(_body);
        var previewPane = Ui.Rows((Ui.Text("Anteprima", 12, FontWeights.SemiBold, secondary: true).WithMargin(12, 8, 12, 6), Ui.Auto), (_preview, Ui.Star));
        previewPane.SetResourceReference(Panel.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Grid.SetColumn(previewPane, 1);
        _bodyArea.Children.Add(previewPane);
        var signatureInfo = Ui.Column(2, _signatureName,
                                      Ui.Text("Si invia con formattazione e immagini al posto del testo della firma.", 12, secondary: true, wrap: true));
        signatureInfo.Width = 190;
        _signaturePreview.CornerRadius = new CornerRadius(6);
        _signaturePreview.BorderThickness = new Thickness(1);
        _signaturePreview.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _signatureStrip.Child = Ui.Columns((signatureInfo, Ui.Auto), (_signaturePreview.WithMargin(10, 0, 0, 0), Ui.Star));
        _signatureStrip.Margin = new Thickness(16, 8, 16, 0);

        var bodyCard = new Border { Child = _bodyArea, Margin = new Thickness(16, 4, 16, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        bodyCard.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
        bodyCard.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        Content = Ui.Rows((commands, Ui.Auto), (Ui.Divider(), Ui.Auto), (fields, Ui.Auto), (bodyCard, Ui.Star), (_signatureStrip, Ui.Auto), (_attachments, Ui.Auto), (_error.WithMargin(16, 0, 16, 10), Ui.Auto));

        InputBindings.Add(new KeyBinding(new Command(() => _ = RunAsync(_model.SendAsync)), Key.Enter, ModifierKeys.Control));
        RenderAttachments();
        RenderTags();
        UpdateMode();
    }

    /// <summary>In HTML si scrive il codice a sinistra e si vede l'anteprima a destra.</summary>
    private void UpdateMode()
    {
        _bodyArea.ColumnDefinitions[1].Width = _d.IsHtml ? Ui.Star : new GridLength(0);
        _body.FontFamily = _d.IsHtml ? new FontFamily("Cascadia Mono, Consolas") : _textFont;
        _body.FontSize = _d.IsHtml ? 12.5 : 14;
        Ui.AutomationName(_body, _d.IsHtml ? "Codice HTML del messaggio" : "Testo del messaggio");
        UpdatePreviews();
    }

    private void UpdatePreviews()
    {
        if (_d.IsHtml) { _preview.Show(_d.ExpandedHtml); _signatureStrip.Visibility = Visibility.Collapsed; return; }
        var sig = _model.SignatureById(_d.SignatureId);
        var visible = sig is { IsHtml: true } && SignatureInsertion.Locate(_d.InsertedSignature, _d.Body, _d.Quote) >= 0;
        _signatureStrip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        _signatureName.Text = $"Firma \"{sig!.Name}\"";
        _signaturePreview.Show(sig.Html);
    }

    private void SetHtml(bool on)
    {
        CollectBody();
        _model.SetHtml(on, _d);
        _body.Text = _d.Body;
        UpdateMode();
        RenderTags();
    }

    private void InsertImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Scegli un'immagine da inserire nel messaggio", Filter = "Immagini|*.png;*.jpg;*.jpeg;*.gif;*.webp" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            CollectBody();
            _model.InsertImage(File.ReadAllBytes(dialog.FileName), MimeKit.MimeTypes.GetMimeType(dialog.FileName), _d);
            _body.Text = _d.Body;
            UpdateMode();
            RenderTags();
        }
        catch (Exception e) { _error.Text = e.Message; }
    }

    private static TextBlock Label(string text) => Ui.Text(text, 13, secondary: true);

    private static Grid FieldRow(string label, FrameworkElement field)
    {
        var g = Ui.Columns((Label(label), Ui.Px(64)), (field, Ui.Star));
        g.MinHeight = 38;
        Ui.AutomationName(field is AddressBox ab ? ab.Box : field, label);
        return g;
    }

    private void LoadSignatures()
    {
        _loadingSignature = true;
        _signature.Items.Clear();
        _signature.Items.Add(new ComboBoxItem { Content = "Nessuna", Tag = null });
        foreach (var s in _model.SignaturesOf(_d.AccountId)) _signature.Items.Add(new ComboBoxItem { Content = s.Name, Tag = s.Id });
        _signature.SelectedItem = _signature.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == _d.SignatureId) ?? _signature.Items[0];
        _signature.ToolTip = "Firma di questo messaggio. La predefinita di ogni casella si sceglie in Impostazioni › Firme.";
        _loadingSignature = false;
    }

    private void CollectBody() => _d.Body = _body.Text;

    private void Collect()
    {
        _d.To = _to.Box.Text;
        _d.Cc = _cc.Box.Text;
        _d.Bcc = _bcc.Box.Text;
        _d.Subject = _subject.Text;
        _d.Body = _body.Text;
    }

    private IEnumerable<object> OptionItems()
    {
        var items = new List<object>();
        var html = new MenuItem { Header = "Formato HTML", IsCheckable = true, IsChecked = _d.IsHtml };
        html.Click += (_, _) => SetHtml(html.IsChecked);
        items.Add(html);
        items.Add(new Separator());
        foreach (var p in Enum.GetValues<MailPriority>())
        {
            var item = new MenuItem { Header = "Priorità " + p.Title().ToLowerInvariant(), IsCheckable = true, IsChecked = _d.Priority == p };
            item.Click += (_, _) => { _d.Priority = p; RenderTags(); };
            items.Add(item);
        }
        items.Add(new Separator());
        var read = new MenuItem { Header = "Chiedi conferma di lettura", IsCheckable = true, IsChecked = _d.ReadReceipt };
        read.Click += (_, _) => { _d.ReadReceipt = read.IsChecked; RenderTags(); };
        var delivery = new MenuItem { Header = "Chiedi ricevuta di consegna", IsCheckable = true, IsChecked = _d.DeliveryReceipt };
        delivery.Click += (_, _) => { _d.DeliveryReceipt = delivery.IsChecked; RenderTags(); };
        items.Add(read);
        items.Add(delivery);
        return items;
    }

    private void RenderTags()
    {
        _tags.Children.Clear();
        void Tag(string text, string glyph)
        {
            var b = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(0, 6, 6, 0),
                                 Child = Ui.Row(5, Ui.Glyph(glyph, 11).Res(TextBlock.ForegroundProperty, "InbooxAccentBrush"),
                                                Ui.Text(text, 12, FontWeights.SemiBold).Res(TextBlock.ForegroundProperty, "InbooxAccentBrush")) };
            b.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush");
            _tags.Children.Add(b);
        }
        if (_d.IsHtml) Tag("HTML", Ui.GCode);
        if (_d.Priority != MailPriority.Normal) Tag(_d.Priority == MailPriority.High ? "Priorità alta" : "Priorità bassa", Ui.GWarning);
        if (_d.ReadReceipt) Tag("Conferma di lettura", Ui.GRead);
        if (_d.DeliveryReceipt) Tag("Ricevuta di consegna", Ui.GCheck);
        _tags.Visibility = _tags.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Attach()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Allega file" };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var f in dialog.FileNames)
        {
            try { _d.Attachments.Add(new OutgoingAttachment { FileName = Path.GetFileName(f), MimeType = MimeKit.MimeTypes.GetMimeType(f), Data = File.ReadAllBytes(f) }); }
            catch (Exception e) { _error.Text = e.Message; }
        }
        RenderAttachments();
    }

    private void RenderAttachments()
    {
        _attachments.Children.Clear();
        foreach (var a in _d.Attachments.ToList())
        {
            var remove = Ui.IconButton(Ui.GCancel, "Rimuovi allegato", () => { _d.Attachments.Remove(a); RenderAttachments(); }, 10);
            remove.Width = 24; remove.Height = 24;
            var chip = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 4, 4), Margin = new Thickness(0, 4, 8, 0), BorderThickness = new Thickness(1),
                                    Child = Ui.Row(8, Ui.Glyph(Ui.GAttach, 13), Ui.Text(a.FileName, 13), Ui.Text(Ui.Bytes(a.Data.Length), 12, secondary: true), remove) };
            chip.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            chip.Cursor = Cursors.Hand;
            chip.ToolTip = "Apri l'anteprima con l'app predefinita";
            chip.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject d && IsInside(d, remove)) return; AttachmentOpener.Open(a.Data, a.FileName); };
            _attachments.Children.Add(chip);
        }
        _attachments.Visibility = _d.Attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsInside(DependencyObject d, DependencyObject container)
    {
        for (DependencyObject? x = d; x is not null; x = VisualTreeHelper.GetParent(x)) if (ReferenceEquals(x, container)) return true;
        return false;
    }

    private async Task RunAsync(Func<ComposeDraft, Task> action)
    {
        if (_busy) return;
        Collect();
        if (action == (Func<ComposeDraft, Task>)_model.SendAsync && _d.To.Trim().Length == 0) { _error.Text = "Indica almeno un destinatario."; return; }
        _busy = true;
        _send.IsEnabled = false;
        _error.Text = "";
        Cursor = Cursors.Wait;
        try
        {
            await action(_d);
            Close();
        }
        catch (Exception e) { _error.Text = e.Message; Log.Write(e); }
        finally { _busy = false; _send.IsEnabled = true; Cursor = null; }
    }
}
