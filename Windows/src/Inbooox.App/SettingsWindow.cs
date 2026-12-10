using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Inbooox.Core;

namespace Inbooox.App;

/// <summary>Impostazioni, con le schede a sinistra come nelle Impostazioni di Windows 11.</summary>
public sealed class SettingsWindow : Window
{
    private readonly AppModel _model = App.Model;
    private readonly ListBox _nav = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(8) };
    private readonly ContentControl _page = new();
    private static readonly (string Glyph, string Title)[] Pages =
    [
        (Ui.GContact, "Account"), ("", "Firme"), (Ui.GEdit, "Composizione"), ("", "Aspetto"), ("", "Regole"), (Ui.GSettings, "Generali"),
    ];

    public SettingsWindow()
    {
        Title = "Impostazioni";
        Width = 900; Height = 640; MinWidth = 760; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Inbooox.png")); } catch { }
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Loaded += (_, _) => Native.ApplyWindowTheme(this);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        foreach (var (glyph, title) in Pages)
            _nav.Items.Add(new ListBoxItem { Content = Ui.Row(12, Ui.Glyph(glyph, 16), Ui.Text(title, 14)), Tag = title, Padding = new Thickness(12, 8, 12, 8) });
        _nav.SelectionChanged += (_, _) => Render();
        _nav.SelectedIndex = 0;
        var version = typeof(App).Assembly.GetName().Version;
        var credit = Ui.Text($"Made with ❤️ by Dieghino · versione {(version is null ? "sviluppo" : version.ToString(3))}", 11, secondary: true);
        credit.TextWrapping = TextWrapping.Wrap;
        credit.TextAlignment = TextAlignment.Center;
        credit.HorizontalAlignment = HorizontalAlignment.Center;
        credit.Margin = new Thickness(0, 8, 0, 12);
        var navPane = new Border { Child = Ui.Rows((_nav, Ui.Star), (credit, Ui.Auto)) };
        Content = Ui.Columns((navPane, Ui.Px(220)), (_page, Ui.Star));
        _model.PropertyChanged += OnModelChanged;
        Closed += (_, _) => _model.PropertyChanged -= OnModelChanged;
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.Accounts) or nameof(AppModel.Rules) or "Accent") Render();
    }

    private void Render()
    {
        var title = (_nav.SelectedItem as ListBoxItem)?.Tag as string ?? "Account";
        FrameworkElement body = title switch
        {
            "Account" => Accounts(),
            "Firme" => new SignaturesPage(),
            "Composizione" => Composing(),
            "Aspetto" => Appearance(),
            "Regole" => Rules(),
            _ => General(),
        };
        var page = Ui.Column(16, Ui.Title(title, 26), body);
        page.Margin = new Thickness(28, 20, 28, 28);
        _page.Content = body is SignaturesPage ? page : Ui.Scroll(page);
    }

    private static Border Group(params UIElement[] rows)
    {
        var s = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) s.Children.Add(Ui.Divider().WithMargin(-16, 12, -16, 12));
            s.Children.Add(rows[i]);
        }
        return Ui.Card(s);
    }

    private static Grid Setting(string title, string? description, UIElement control)
    {
        var text = Ui.Column(2, Ui.Text(title, 14, wrap: true));
        if (description is not null) text.Children.Add(Ui.Caption(description));
        return Ui.Columns((text.WithMargin(0, 0, 16, 0), Ui.Star), (control, Ui.Auto));
    }

    private static CheckBox Switch(bool value, Action<bool> changed)
    {
        var c = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current.TryFindResource("ToggleSwitchStyle") is Style s) c.Style = s;
        c.Click += (_, _) => changed(c.IsChecked == true);
        return c;
    }

    // MARK: Account

    private FrameworkElement Accounts()
    {
        var list = new StackPanel();
        if (_model.Accounts.Count == 0) list.Children.Add(Ui.Caption("Nessun account configurato."));
        foreach (var a in _model.Accounts)
        {
            var kind = a.Kind switch { AccountKind.Imap => $"IMAP · {a.ImapHost}", AccountKind.Gmail => "Gmail (API Google)", _ => "Account dimostrativo, solo su questo PC" };
            var actions = Ui.Row(8);
            if (a.Kind != AccountKind.Demo) actions.Children.Add(Ui.Button("Modifica…", () => new AccountEditor(a) { Owner = this }.ShowDialog()));
            actions.Children.Add(Ui.Button("Rimuovi", () =>
            {
                if (Ui.Confirm($"Rimuovere l'account {a.Name}?", "La posta resta sul server e i backup già fatti restano nell'archivio. Vengono rimossi solo i dati locali e la password salvata.", "Rimuovi"))
                    _model.Remove(a);
            }, danger: true));
            var row = Ui.Columns((Ui.Dot(Theme.PaletteColor(a.ColorIndex), 10).WithMargin(0, 0, 12, 0), Ui.Auto),
                                 (Ui.Column(0, Ui.Text(a.Name, 14, FontWeights.SemiBold), Ui.Caption($"{a.Email} — {kind}", false)), Ui.Star), (actions, Ui.Auto));
            list.Children.Add(Ui.Card(row, 14).WithMargin(0, 0, 0, 8));
        }
        return Ui.Column(12, list, Ui.Row(8, Ui.Button("Aggiungi account…", () => new AccountEditor(null) { Owner = this }.ShowDialog(), Ui.GAdd, primary: true),
                                            Ui.Button("Aggiungi account demo", _model.AddDemoAccount)));
    }

    // MARK: Composizione

    private FrameworkElement Composing()
    {
        var s = _model.Settings;
        var priority = new ComboBox { Width = 140 };
        foreach (var p in Enum.GetValues<MailPriority>()) priority.Items.Add(new ComboBoxItem { Content = p.Title(), Tag = p });
        priority.SelectedItem = priority.Items.OfType<ComboBoxItem>().First(i => (MailPriority)i.Tag == s.DefaultPriority);
        priority.SelectionChanged += (_, _) => { s.DefaultPriority = (MailPriority)((ComboBoxItem)priority.SelectedItem).Tag; s.Save(); };
        return Ui.Column(12,
            Ui.Text("Per ogni nuovo messaggio", 14, FontWeights.SemiBold),
            Group(
                Setting("Chiedi sempre la conferma di lettura", null, Switch(s.AlwaysReadReceipt, v => { s.AlwaysReadReceipt = v; s.Save(); })),
                Setting("Chiedi sempre la ricevuta di consegna", null, Switch(s.AlwaysDeliveryReceipt, v => { s.AlwaysDeliveryReceipt = v; s.Save(); })),
                Setting("Priorità predefinita", null, priority),
                Setting("Applica anche a risposte e inoltri", null, Switch(s.DefaultsApplyToReplies, v => { s.DefaultsApplyToReplies = v; s.Save(); }))),
            Ui.Caption("Sono valori di partenza: nella finestra del messaggio puoi sempre cambiarli dal pulsante Opzioni."),
            Ui.Text("Da sapere", 14, FontWeights.SemiBold).WithMargin(0, 8, 0, 0),
            Group(Ui.Caption("La conferma di lettura è una richiesta: il destinatario può rifiutarla e molti programmi di posta la ignorano."),
                  Ui.Caption("La ricevuta di consegna funziona solo se il server di posta in uscita la supporta. Gmail non la offre: il messaggio parte comunque e Inbooox ti avvisa.")));
    }

    // MARK: Aspetto

    private FrameworkElement Appearance()
    {
        var swatches = new WrapPanel();
        foreach (var (name, hex) in Theme.Presets)
        {
            var selected = string.Equals(_model.Settings.AccentHex, hex, StringComparison.OrdinalIgnoreCase);
            var circle = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = new SolidColorBrush(Theme.Parse(hex)!.Value),
                                      Child = selected ? Ui.Glyph(Ui.GCheck, 14, Brushes.White) : null, BorderThickness = new Thickness(selected ? 3 : 0) };
            circle.SetResourceReference(Border.BorderBrushProperty, "TextFillColorPrimaryBrush");
            var label = Ui.Text(name, 12, secondary: !selected);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Button { Content = Ui.Column(6, circle, label), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(6) };
            b.Click += (_, _) => _model.SetAccent(hex);
            Ui.AutomationName(b, "Colore " + name);
            swatches.Children.Add(b);
        }
        var custom = Ui.Field(_model.Settings.AccentHex);
        custom.Width = 110;
        var apply = Ui.Button("Applica", () => { if (Theme.Parse(custom.Text) is { } c) _model.SetAccent(Theme.ToHex(c)); else _model.Say("Scrivi un colore nel formato #0E7377.", true); });
        var preview = Ui.Row(14, new Image { Width = 40, Height = 40, Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Inbooox.png")) },
                             new System.Windows.Shapes.Ellipse { Width = 8, Height = 8 }.Res(System.Windows.Shapes.Shape.FillProperty, "InbooxAccentFillBrush"),
                             Ui.Text("Messaggio non letto", 14, FontWeights.SemiBold), Ui.Text("09:41", 12).Res(TextBlock.ForegroundProperty, "InbooxAccentBrush"),
                             Ui.Button("Pulsante principale", () => { }, primary: true));
        return Ui.Column(12,
            Ui.Text("Colore principale", 14, FontWeights.SemiBold),
            Group(swatches, Setting("Colore personalizzato", "Codice esadecimale, ad esempio #0E7377.", Ui.Row(8, custom, apply))),
            Ui.Caption("In tema scuro il colore viene schiarito automaticamente, così testi e icone restano leggibili."),
            Ui.Text("Anteprima", 14, FontWeights.SemiBold).WithMargin(0, 8, 0, 0), Ui.Card(preview),
            Ui.Text("Tema", 14, FontWeights.SemiBold).WithMargin(0, 8, 0, 0),
            Ui.Card(Ui.Caption("Inbooox segue il tema chiaro o scuro di Windows, anche nel corpo dei messaggi. Le email impaginate con sfondi propri restano su fondo chiaro per non alterarne i colori.")));
    }

    // MARK: Regole

    private FrameworkElement Rules()
    {
        string Describe(MailRule r)
        {
            var field = r.Field switch { RuleField.From => "il mittente", RuleField.To => "il destinatario", _ => "l'oggetto" };
            var action = r.Action switch
            {
                RuleAction.Move => $"sposta in \"{_model.Folders.FirstOrDefault(f => f.Path == r.FolderPath && f.AccountId == r.AccountId)?.Name ?? r.FolderPath}\"",
                RuleAction.Space => $"salva nello spazio \"{_model.Spaces.FirstOrDefault(s => s.Id == r.SpaceId)?.Name ?? "?"}\"",
                RuleAction.MarkRead => "segna come letto",
                _ => "contrassegna",
            };
            return $"Se {field} contiene \"{r.Contains}\", {action}";
        }
        var list = new StackPanel();
        if (_model.Rules.Count == 0) list.Children.Add(Ui.Card(Ui.Caption("Nessuna regola. Esempio: \"Se il mittente contiene banca, sposta in Documenti\".")));
        foreach (var r in _model.Rules)
        {
            var enabled = Switch(r.Enabled, v => { var c = r.Clone(); c.Enabled = v; _model.Save(c); });
            var row = Ui.Columns((enabled.WithMargin(0, 0, 12, 0), Ui.Auto),
                                 (Ui.Column(0, Ui.Text(Describe(r), 14, wrap: true), Ui.Caption(r.AccountId.Length == 0 ? "Tutti gli account" : _model.Account(r.AccountId)?.Name ?? "Account rimosso", false)), Ui.Star),
                                 (Ui.Row(8, Ui.Button("Modifica…", () => RuleEditor.Show(r)), Ui.Button("Elimina", () => _model.Delete(r), danger: true)), Ui.Auto));
            list.Children.Add(Ui.Card(row, 14).WithMargin(0, 0, 0, 8));
        }
        var add = Ui.Button("Nuova regola…", () => RuleEditor.Show(new MailRule { AccountId = _model.Accounts.FirstOrDefault()?.Id ?? "" }), Ui.GAdd, primary: true);
        add.IsEnabled = _model.Accounts.Count > 0;
        add.HorizontalAlignment = HorizontalAlignment.Left;
        return Ui.Column(12, Ui.Caption("Le regole si applicano ai nuovi messaggi in arrivo, quando Inbooox controlla la posta. Vale la prima che corrisponde."), list, add);
    }

    // MARK: Generali

    private FrameworkElement General()
    {
        var s = _model.Settings;
        return Ui.Column(12,
            Ui.Text("Privacy", 14, FontWeights.SemiBold),
            Group(Setting("Blocca le immagini remote nei messaggi",
                          "Molte newsletter usano immagini invisibili per sapere quando apri un messaggio. Puoi sempre mostrarle caso per caso.",
                          Switch(s.BlockRemoteImages, v => { s.BlockRemoteImages = v; s.Save(); }))),
            Ui.Text("Dati", 14, FontWeights.SemiBold).WithMargin(0, 8, 0, 0),
            Group(Setting("Dati dell'app", Paths.Roaming, Ui.Button("Apri", () => Process.Start(new ProcessStartInfo(Paths.Roaming) { UseShellExecute = true }))),
                  Setting("Cartella dei backup", s.BackupRoot, Ui.Button("Apri", () => Process.Start(new ProcessStartInfo(s.BackupRoot) { UseShellExecute = true }))),
                  Setting("Registro degli errori", "Se qualcosa non funziona, questo file aiuta a capire cosa è successo.",
                          Ui.Button("Apri", () => { if (System.IO.File.Exists(Log.FilePath)) Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); else _model.Say("Nessun errore registrato."); }))),
            Ui.Caption("Le password e i token di accesso sono cifrati con la protezione dati di Windows: solo il tuo utente, su questo PC, può leggerli."),
            Ui.Caption($"Inbooox {typeof(App).Assembly.GetName().Version?.ToString(3)} per Windows"));
    }
}

/// <summary>Firme: per ogni casella, più firme e una predefinita.</summary>
public sealed class SignaturesPage : Grid
{
    private readonly AppModel _model = App.Model;
    private readonly ListBox _accounts = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ContentControl _editor = new();
    private string? _signatureId;

    public SignaturesPage()
    {
        Height = 520;
        foreach (var a in _model.Accounts)
            _accounts.Items.Add(new ListBoxItem { Tag = a.Id, Padding = new Thickness(10, 6, 10, 6),
                                                  Content = Ui.Column(0, Ui.Text(a.Name, 14), Ui.Caption(_model.DefaultSignature(a.Id)?.Name ?? "Nessuna firma", false)) });
        _accounts.SelectionChanged += (_, _) => { _signatureId = null; Render(); };
        var left = new Border { Child = _accounts, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
        left.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        Children.Add(_model.Accounts.Count == 0
            ? Ui.Empty(Ui.GContact, "Nessuna casella", "Aggiungi un account per creare le sue firme.")
            : Ui.Columns((left, Ui.Px(200)), (_editor.WithMargin(16, 0, 0, 0), Ui.Star)));
        if (_model.Accounts.Count > 0) _accounts.SelectedIndex = 0;
    }

    private void RefreshAccountCaptions()
    {
        foreach (var item in _accounts.Items.OfType<ListBoxItem>())
            if (_model.Account((string)item.Tag) is { } a)
                item.Content = Ui.Column(0, Ui.Text(a.Name, 14), Ui.Caption(_model.DefaultSignature(a.Id)?.Name ?? "Nessuna firma", false));
    }

    private void Render()
    {
        if ((_accounts.SelectedItem as ListBoxItem)?.Tag is not string accountId || _model.Account(accountId) is not { } account) { _editor.Content = null; return; }
        var list = _model.SignaturesOf(accountId);
        _signatureId ??= _model.DefaultSignature(accountId)?.Id ?? list.FirstOrDefault()?.Id;

        var defaultBox = new ComboBox { MinWidth = 200 };
        defaultBox.Items.Add(new ComboBoxItem { Content = "Nessuna", Tag = "" });
        foreach (var s in list) defaultBox.Items.Add(new ComboBoxItem { Content = s.Name, Tag = s.Id });
        var currentDefault = _model.DefaultSignatureIds.GetValueOrDefault(accountId) ?? "";
        defaultBox.SelectedItem = defaultBox.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == currentDefault);
        defaultBox.SelectionChanged += (_, _) =>
        {
            var id = (string)((ComboBoxItem)defaultBox.SelectedItem).Tag;
            _model.SetDefaultSignature(accountId, id.Length == 0 ? null : id);
            RefreshAccountCaptions();
            Render();
        };

        var names = new ListBox { MinHeight = 200 };
        foreach (var s in list)
        {
            var isDefault = currentDefault == s.Id;
            names.Items.Add(new ListBoxItem { Tag = s.Id, Content = Ui.Columns((Ui.Text(s.Name, 14), Ui.Star), (isDefault ? Ui.Glyph(Ui.GCheck, 12).Tip("Predefinita") : new TextBlock(), Ui.Auto)),
                                              HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        names.SelectedItem = names.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == _signatureId);
        names.SelectionChanged += (_, _) => { _signatureId = (names.SelectedItem as ListBoxItem)?.Tag as string; Render(); };
        var add = Ui.IconButton(Ui.GAdd, "Nuova firma", () => { _signatureId = _model.AddSignature(accountId).Id; RefreshAccountCaptions(); Render(); }, 13);
        var remove = Ui.IconButton("", "Elimina firma", () =>
        {
            if (list.FirstOrDefault(s => s.Id == _signatureId) is not { } sig) return;
            if (!Ui.Confirm($"Eliminare la firma \"{sig.Name}\"?", "I messaggi già inviati non cambiano.", "Elimina")) return;
            _model.Delete(sig);
            _signatureId = null;
            RefreshAccountCaptions();
            Render();
        }, 13);
        remove.IsEnabled = _signatureId is not null;
        var leftCol = Ui.Rows((names, Ui.Star), (Ui.Row(4, add, remove).WithMargin(0, 6, 0, 0), Ui.Auto));

        FrameworkElement right;
        if (list.FirstOrDefault(s => s.Id == _signatureId) is { } selected)
        {
            var name = Ui.Field(selected.Name);
            Ui.AutomationName(name, "Nome della firma");
            var isHtml = selected.IsHtml;
            // In HTML le immagini compaiono come segnaposto brevi: i data: sarebbero lunghissimi da leggere.
            var (collapsed, images) = HtmlMail.CollapseImages(selected.Html);
            var text = Ui.Field(isHtml ? collapsed : selected.Text, multiline: true);
            var textFont = text.FontFamily;
            var preview = new HtmlPreview { Height = 110, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            preview.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            var previewBlock = Ui.Column(4, Ui.Caption("Anteprima", false), preview).WithMargin(0, 8, 0, 0);
            var hint = Ui.Caption("", true);
            var format = new ComboBox { MinWidth = 110 };
            format.Items.Add(new ComboBoxItem { Content = "Testo" });
            format.Items.Add(new ComboBoxItem { Content = "HTML" });
            format.SelectedIndex = isHtml ? 1 : 0;
            format.ToolTip = "Testo semplice, oppure HTML con formattazione e immagini";
            Ui.AutomationName(format, "Formato della firma");
            string Expanded() => HtmlMail.ExpandImages(text.Text, images);
            void ApplyMode()
            {
                text.FontFamily = isHtml ? new FontFamily("Cascadia Mono, Consolas") : textFont;
                text.FontSize = isHtml ? 12.5 : 14;
                text.Height = isHtml ? 130 : 220;
                Ui.AutomationName(text, isHtml ? "Codice HTML della firma" : "Testo della firma");
                previewBlock.Visibility = isHtml ? Visibility.Visible : Visibility.Collapsed;
                hint.Text = isHtml
                    ? "Nei messaggi in testo semplice la firma si vede come testo mentre scrivi, ma viene inviata con formattazione e immagini. Le modifiche si salvano quando passi a un altro campo."
                    : "Le modifiche si salvano quando passi a un altro campo.";
                if (isHtml) preview.Show(Expanded());
            }
            void Commit()
            {
                var newName = name.Text.Trim().Length > 0 ? name.Text.Trim() : "Firma";
                string html = "", plain;
                if (isHtml && text.Text.Trim().Length > 0) { html = Expanded(); plain = HtmlMail.ToPlain(html).Trim(); }
                else plain = isHtml ? "" : text.Text;
                if (selected.Name == newName && selected.Text == plain && selected.Html == html) return;
                selected.Name = newName;
                selected.Text = plain;
                selected.Html = html;
                _model.Save(selected);
                RefreshAccountCaptions();
            }
            format.SelectionChanged += (_, _) =>
            {
                var on = format.SelectedIndex == 1;
                if (on == isHtml) return;
                if (on) { text.Text = HtmlMail.Escape(text.Text); images.Clear(); }
                else text.Text = HtmlMail.ToPlain(Expanded()).Trim();
                isHtml = on;
                ApplyMode();
                Commit();
            };
            text.TextChanged += (_, _) => { if (isHtml) preview.Show(Expanded()); };
            void InsertImage()
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Scegli l'immagine della firma, per esempio il logo", Filter = "Immagini|*.png;*.jpg;*.jpeg;*.gif;*.webp" };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                byte[] data;
                try { data = File.ReadAllBytes(dialog.FileName); }
                catch (Exception e) { MessageBox.Show(Window.GetWindow(this), e.Message, "Immagine non inserita"); return; }
                if (data.Length > HtmlMail.MaxImageBytes)
                {
                    MessageBox.Show(Window.GetWindow(this), $"L'immagine è troppo grande ({Ui.Bytes(data.Length)}): il massimo è {Ui.Bytes(HtmlMail.MaxImageBytes)}. Usane una più piccola.", "Immagine non inserita");
                    return;
                }
                if (!isHtml) format.SelectedIndex = 1;
                var uri = HtmlMail.DataUriOf(data, MimeKit.MimeTypes.GetMimeType(dialog.FileName));
                var token = HtmlMail.TokenFor(uri);
                images[token] = uri;
                text.Text += (text.Text.Length > 0 ? "<br>\n" : "") + HtmlMail.ImageTag(token, maxWidth: "240px");
                Commit();
            }
            name.LostFocus += (_, _) => Commit();
            text.LostFocus += (_, _) => Commit();
            ApplyMode();
            right = Ui.Rows((Ui.Columns((Ui.Labeled("Nome", name), Ui.Star), (Ui.Labeled("Formato", format).WithMargin(10, 0, 0, 0), Ui.Auto)), Ui.Auto),
                            (Ui.Labeled("Firma", text).WithMargin(0, 10, 0, 0), Ui.Auto),
                            (previewBlock, Ui.Auto),
                            (Ui.Columns((Ui.Button("Inserisci immagine…", InsertImage, Ui.GImage), Ui.Auto), (new Border(), Ui.Star), (Ui.Button("Salva", Commit, Ui.GSave), Ui.Auto)).WithMargin(0, 10, 0, 0), Ui.Auto),
                            (hint.WithMargin(0, 6, 0, 0), Ui.Auto));
        }
        else
        {
            var empty = Ui.Column(10, Ui.Text(list.Count == 0 ? "Questa casella non ha ancora firme." : "Scegli una firma da modificare.", 14, secondary: true));
            if (list.Count == 0) empty.Children.Add(Ui.Button("Crea la prima firma", () => { _signatureId = _model.AddSignature(accountId).Id; RefreshAccountCaptions(); Render(); }, Ui.GAdd, primary: true));
            empty.VerticalAlignment = VerticalAlignment.Center;
            right = empty;
        }
        _editor.Content = Ui.Rows(
            (Ui.Columns((Ui.Text($"Firma predefinita per {account.Name}", 14), Ui.Star), (defaultBox, Ui.Auto)), Ui.Auto),
            (Ui.Caption($"Viene inserita da sola in ogni nuovo messaggio, risposta e inoltro inviati da {account.Email}. Puoi cambiarla messaggio per messaggio.").WithMargin(0, 4, 0, 12), Ui.Auto),
            (Ui.Columns((leftCol, Ui.Px(190)), (right.WithMargin(14, 0, 0, 0), Ui.Star)), Ui.Star));
    }
}

public static class RuleEditor
{
    public static void Show(MailRule original)
    {
        var model = App.Model;
        var r = original.Clone();
        var account = new ComboBox { MinWidth = 260 };
        account.Items.Add(new ComboBoxItem { Content = "Tutti gli account", Tag = "" });
        foreach (var a in model.Accounts) account.Items.Add(new ComboBoxItem { Content = a.Name, Tag = a.Id });
        account.SelectedItem = account.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == r.AccountId) ?? account.Items[0];
        var field = new ComboBox { MinWidth = 260 };
        foreach (var (f, label) in new[] { (RuleField.From, "il mittente"), (RuleField.To, "il destinatario"), (RuleField.Subject, "l'oggetto") })
            field.Items.Add(new ComboBoxItem { Content = label, Tag = f });
        field.SelectedItem = field.Items.OfType<ComboBoxItem>().First(i => (RuleField)i.Tag == r.Field);
        var contains = Ui.Field(r.Contains, "es. fatture@ oppure newsletter");
        var action = new ComboBox { MinWidth = 260 };
        foreach (var (a, label) in new[] { (RuleAction.Move, "Sposta in una cartella"), (RuleAction.Space, "Salva una copia in uno spazio"), (RuleAction.MarkRead, "Segna come letto"), (RuleAction.Flag, "Contrassegna") })
            action.Items.Add(new ComboBoxItem { Content = label, Tag = a });
        action.SelectedItem = action.Items.OfType<ComboBoxItem>().First(i => (RuleAction)i.Tag == r.Action);
        var target = new ComboBox { MinWidth = 260 };
        var targetLabel = Ui.Text("", 13);
        var note = Ui.Caption("");
        void LoadTargets()
        {
            target.Items.Clear();
            var acc = (string)((ComboBoxItem)account.SelectedItem).Tag;
            var act = (RuleAction)((ComboBoxItem)action.SelectedItem).Tag;
            target.Visibility = targetLabel.Visibility = act is RuleAction.Move or RuleAction.Space ? Visibility.Visible : Visibility.Collapsed;
            note.Text = "";
            if (act == RuleAction.Move)
            {
                targetLabel.Text = "Cartella";
                if (acc.Length == 0) { note.Text = "Per spostare in una cartella scegli un account specifico."; target.Visibility = Visibility.Collapsed; }
                foreach (var f in model.FoldersOf(acc).Where(f => f.Role != FolderRole.Inbox)) target.Items.Add(new ComboBoxItem { Content = f.Name, Tag = f.Path });
                target.SelectedItem = target.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == r.FolderPath);
            }
            else if (act == RuleAction.Space)
            {
                targetLabel.Text = "Spazio";
                if (model.Spaces.Count == 0) note.Text = "Crea prima uno spazio dalla colonna delle cartelle.";
                foreach (var s in model.Spaces) target.Items.Add(new ComboBoxItem { Content = s.Name, Tag = s.Id });
                target.SelectedItem = target.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == r.SpaceId);
            }
        }
        account.SelectionChanged += (_, _) => LoadTargets();
        action.SelectionChanged += (_, _) => LoadTargets();
        LoadTargets();
        Window? w = null;
        var save = Ui.Button("Salva", () =>
        {
            r.AccountId = (string)((ComboBoxItem)account.SelectedItem).Tag;
            r.Field = (RuleField)((ComboBoxItem)field.SelectedItem).Tag;
            r.Contains = contains.Text.Trim();
            r.Action = (RuleAction)((ComboBoxItem)action.SelectedItem).Tag;
            var t = (target.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            if (r.Action == RuleAction.Move) r.FolderPath = t;
            if (r.Action == RuleAction.Space) r.SpaceId = t;
            var valid = r.Contains.Length > 0 && (r.Action != RuleAction.Move || (r.FolderPath.Length > 0 && r.AccountId.Length > 0)) && (r.Action != RuleAction.Space || r.SpaceId.Length > 0);
            if (!valid) { note.Text = "Completa la regola: testo da cercare e destinazione."; return; }
            model.Save(r);
            w!.Close();
        }, primary: true);
        save.IsDefault = true;
        w = Ui.Dialog("Regola", Ui.Column(12, Ui.Title("Regola"),
            Ui.Text("Quando arriva un messaggio", 14, FontWeights.SemiBold),
            Ui.Labeled("Account", account), Ui.Labeled("Se", field), Ui.Labeled("contiene", contains),
            Ui.Text("Allora", 14, FontWeights.SemiBold).WithMargin(0, 8, 0, 0),
            Ui.Labeled("Azione", action), Ui.Column(4, targetLabel, target), note,
            Ui.Buttons(Ui.Button("Annulla", () => w!.Close()), save)), 480);
        w.ShowDialog();
    }
}

/// <summary>Aggiunta e modifica di un account IMAP o Gmail.</summary>
public sealed class AccountEditor : Window
{
    private sealed record Preset(string Name, string Imap, string Smtp, int SmtpPort, ConnectionSecurity SmtpSecurity, string Hint);

    private static readonly Preset[] Presets =
    [
        new("Gmail", "imap.gmail.com", "smtp.gmail.com", 465, ConnectionSecurity.Tls, "Serve una \"password per le app\": Account Google › Sicurezza › Verifica in due passaggi › Password per le app."),
        new("iCloud", "imap.mail.me.com", "smtp.mail.me.com", 587, ConnectionSecurity.StartTls, "Serve una password specifica per le app, da creare su account.apple.com › Accesso e sicurezza."),
        new("Yahoo", "imap.mail.yahoo.com", "smtp.mail.yahoo.com", 465, ConnectionSecurity.Tls, "Serve una password per le app, da generare nelle impostazioni di sicurezza dell'account Yahoo."),
        new("Libero", "imapmail.libero.it", "smtp.libero.it", 465, ConnectionSecurity.Tls, ""),
        new("Aruba", "imaps.aruba.it", "smtps.aruba.it", 465, ConnectionSecurity.Tls, ""),
        new("Altro provider", "", "", 465, ConnectionSecurity.Tls, ""),
    ];

    private readonly AppModel _model = App.Model;
    private readonly Account? _existing;
    private readonly Account _a;
    private bool _gmailLinked;

    public AccountEditor(Account? existing)
    {
        _existing = existing;
        _a = existing?.Clone() ?? new Account { Kind = AccountKind.Imap };
        _gmailLinked = existing is not null && _model.Secrets.Get(SecretKeys.GmailRefresh(existing.Id)) is not null;
        Title = existing is null ? "Aggiungi account" : "Modifica account";
        Width = 600; Height = 720; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Loaded += (_, _) => Native.ApplyWindowTheme(this);
        Build();
    }

    private void Build()
    {
        var email = Ui.Field(_a.Email); var display = Ui.Field(_a.DisplayName); var name = Ui.Field(_a.Name);
        var status = Ui.Text("", 13, wrap: true);
        var busy = new ProgressBar { IsIndeterminate = true, Width = 80, Visibility = Visibility.Collapsed };
        var kind = new StackPanel { Orientation = Orientation.Horizontal };
        var imapPanel = new StackPanel();
        var gmailPanel = new StackPanel();

        void Status(string text, bool ok) { status.Text = text; status.Foreground = new SolidColorBrush(ok ? Color.FromRgb(0x2E, 0xA0, 0x4F) : Color.FromRgb(0xD1, 0x34, 0x38)); }

        // IMAP
        var preset = new ComboBox { MinWidth = 240 };
        foreach (var p in Presets) preset.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p });
        var hint = Ui.Caption("");
        var password = new PasswordBox { MinHeight = 32 };
        Ui.AutomationName(password, "Password");
        var username = Ui.Field(_a.Username, "Nome utente, se diverso dall'email");
        var imapHost = Ui.Field(_a.ImapHost); var imapPort = Ui.Field(_a.ImapPort.ToString()); imapPort.Width = 80;
        var smtpHost = Ui.Field(_a.SmtpHost); var smtpPort = Ui.Field(_a.SmtpPort.ToString()); smtpPort.Width = 80;
        ComboBox Security(ConnectionSecurity value)
        {
            var c = new ComboBox { Width = 120 };
            c.Items.Add(new ComboBoxItem { Content = "TLS", Tag = ConnectionSecurity.Tls });
            c.Items.Add(new ComboBoxItem { Content = "STARTTLS", Tag = ConnectionSecurity.StartTls });
            c.SelectedItem = c.Items.OfType<ComboBoxItem>().First(i => (ConnectionSecurity)i.Tag == value);
            return c;
        }
        var imapSec = Security(_a.ImapSecurity); var smtpSec = Security(_a.SmtpSecurity);
        preset.SelectionChanged += (_, _) =>
        {
            var p = (Preset)((ComboBoxItem)preset.SelectedItem).Tag;
            hint.Text = p.Hint;
            if (p.Imap.Length == 0) return;
            imapHost.Text = p.Imap; imapPort.Text = "993"; imapSec.SelectedIndex = 0;
            smtpHost.Text = p.Smtp; smtpPort.Text = p.SmtpPort.ToString(); smtpSec.SelectedIndex = p.SmtpSecurity == ConnectionSecurity.Tls ? 0 : 1;
        };
        preset.SelectedItem = preset.Items.OfType<ComboBoxItem>().FirstOrDefault(i => ((Preset)i.Tag).Imap == _a.ImapHost && _a.ImapHost.Length > 0)
                              ?? (_existing is null ? preset.Items[0] : preset.Items[^1]);

        void Collect()
        {
            _a.Email = email.Text.Trim(); _a.DisplayName = display.Text.Trim(); _a.Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : _a.Email;
            _a.Username = username.Text.Trim(); _a.ImapHost = imapHost.Text.Trim(); _a.SmtpHost = smtpHost.Text.Trim();
            _a.ImapPort = int.TryParse(imapPort.Text, out var ip) ? ip : 993; _a.SmtpPort = int.TryParse(smtpPort.Text, out var sp) ? sp : 465;
            _a.ImapSecurity = (ConnectionSecurity)((ComboBoxItem)imapSec.SelectedItem).Tag; _a.SmtpSecurity = (ConnectionSecurity)((ComboBoxItem)smtpSec.SelectedItem).Tag;
        }

        var verify = Ui.Button("Verifica connessione", async () =>
        {
            Collect();
            busy.Visibility = Visibility.Visible;
            var typed = password.Password;
            var draft = _a.Clone();
            using var provider = new ImapProvider(draft, () => typed.Length > 0 ? typed : _model.Secrets.Get(SecretKeys.Password(draft.Id)));
            try { var folders = await provider.ListFoldersAsync(); Status($"Connessione riuscita: trovate {folders.Count} cartelle.", true); }
            catch (Exception e) { Status(e.Message, false); }
            finally { busy.Visibility = Visibility.Collapsed; }
        });
        imapPanel.Children.Add(Ui.Column(12,
            Ui.Labeled("Provider", preset), hint,
            Ui.Labeled(_existing is null ? "Password o password per le app" : "Password (lascia vuoto per non cambiarla)", password),
            Ui.Labeled("Nome utente (se diverso dall'email)", username),
            Ui.Labeled("Server IMAP", Ui.Columns((imapHost, Ui.Star), (imapPort.WithMargin(8, 0, 0, 0), Ui.Auto), (imapSec.WithMargin(8, 0, 0, 0), Ui.Auto))),
            Ui.Labeled("Server SMTP", Ui.Columns((smtpHost, Ui.Star), (smtpPort.WithMargin(8, 0, 0, 0), Ui.Auto), (smtpSec.WithMargin(8, 0, 0, 0), Ui.Auto))),
            verify));

        // Gmail
        var clientId = Ui.Field(_a.GmailClientId, "…apps.googleusercontent.com");
        var secret = new PasswordBox { MinHeight = 32, Password = _existing is null ? "" : _model.Secrets.Get(SecretKeys.GmailSecret(_existing.Id)) ?? "" };
        var linked = Ui.Text(_gmailLinked ? "✓ Collegato" : "", 13, FontWeights.SemiBold);
        linked.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x4F));
        var link = Ui.Button(_gmailLinked ? "Ricollega a Google" : "Collega a Google", async () =>
        {
            Collect();
            _a.GmailClientId = clientId.Text.Trim();
            if (_a.GmailClientId.Length == 0 || !_a.Email.Contains('@')) { Status("Inserisci email e ID client.", false); return; }
            busy.Visibility = Visibility.Visible;
            Status("Completa l'accesso nel browser…", true);
            try
            {
                var refresh = await GoogleOAuth.AuthorizeAsync(_a.GmailClientId, secret.Password, _a.Email, uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }));
                _model.Secrets.Set(SecretKeys.GmailRefresh(_a.Id), refresh);
                _model.Secrets.Set(SecretKeys.GmailSecret(_a.Id), secret.Password);
                _gmailLinked = true;
                linked.Text = "✓ Collegato";
                Status("Account Google collegato.", true);
                Activate();
            }
            catch (Exception e) { Status(e.Message, false); }
            finally { busy.Visibility = Visibility.Collapsed; }
        }, primary: true);
        gmailPanel.Children.Add(Ui.Column(12,
            Ui.Caption("Per usare l'API Gmail serve un tuo client OAuth: su console.cloud.google.com crea un progetto, abilita \"Gmail API\", configura la schermata di consenso aggiungendoti come utente di test, poi crea credenziali di tipo \"App desktop\" e copia qui ID client e segreto."),
            Ui.Labeled("ID client", clientId), Ui.Labeled("Segreto client", secret), Ui.Row(12, link, linked)));

        void ShowKind()
        {
            imapPanel.Visibility = _a.Kind == AccountKind.Imap ? Visibility.Visible : Visibility.Collapsed;
            gmailPanel.Visibility = _a.Kind == AccountKind.Gmail ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_existing is null)
        {
            foreach (var (k, label) in new[] { (AccountKind.Imap, "IMAP / SMTP"), (AccountKind.Gmail, "Gmail (API Google)") })
            {
                var radio = new RadioButton { Content = label, GroupName = "kind", IsChecked = _a.Kind == k, Margin = new Thickness(0, 0, 20, 0) };
                radio.Checked += (_, _) => { _a.Kind = k; ShowKind(); };
                kind.Children.Add(radio);
            }
        }
        ShowKind();

        var save = Ui.Button("Salva", () =>
        {
            Collect();
            _a.GmailClientId = clientId.Text.Trim();
            if (!_a.Email.Contains('@')) { Status("Inserisci un indirizzo email valido.", false); return; }
            if (_a.Kind == AccountKind.Imap)
            {
                if (_a.ImapHost.Length == 0 || _a.SmtpHost.Length == 0) { Status("Indica i server IMAP e SMTP.", false); return; }
                if (_existing is null && password.Password.Length == 0) { Status("Inserisci la password.", false); return; }
                if (password.Password.Length > 0) _model.Secrets.Set(SecretKeys.Password(_a.Id), password.Password);
            }
            else if (!_gmailLinked) { Status("Collega prima l'account a Google.", false); return; }
            if (_existing is null) _a.ColorIndex = _model.Accounts.Count;
            _model.Save(_a);
            Close();
        }, primary: true);
        save.IsDefault = true;

        var form = Ui.Column(14, Ui.Title(Title, 22), kind,
            Ui.Card(Ui.Column(12, Ui.Labeled("Email", email), Ui.Labeled("Il tuo nome (come compari ai destinatari)", display), Ui.Labeled("Nome dell'account (es. Lavoro)", name))),
            Ui.Card(Ui.Column(0, imapPanel, gmailPanel)),
            Ui.Caption("Le firme di ogni casella, e quella predefinita, si gestiscono in Impostazioni › Firme."),
            Ui.Row(10, busy, status));
        form.Margin = new Thickness(24, 20, 24, 12);
        var footer = Ui.Buttons(Ui.Button("Annulla", Close), save);
        footer.Margin = new Thickness(24, 8, 24, 20);
        Content = Ui.Rows((Ui.Scroll(form), Ui.Star), (footer, Ui.Auto));
    }
}
