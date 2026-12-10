using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Inbooox.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Inbooox.App;

/// <summary>Mostra un messaggio: intestazione, allegati e corpo. Usato dalla posta e dall'archivio.</summary>
public sealed class MessageView : Grid
{
    private readonly AppModel _model = App.Model;
    private readonly StackPanel _top = new();
    private readonly Border _bodyHost = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(16, 0, 16, 16), ClipToBounds = true };
    private WebView2? _web;
    private bool _webFailed;
    private ParsedMessage? _message;
    private bool _showRemote;
    private bool _flagged;
    private bool _showReceipt;

    private static Task<CoreWebView2Environment>? _environment;

    public MessageView()
    {
        _bodyHost.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        _bodyHost.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        SetRow(_top, 0);
        SetRow(_bodyHost, 1);
        Children.Add(_top);
        Children.Add(_bodyHost);
    }

    public void Show(ParsedMessage? message, bool flagged = false, bool offerReceipt = false)
    {
        if (!ReferenceEquals(message, _message)) _showRemote = false;
        _message = message;
        _flagged = flagged;
        _showReceipt = offerReceipt;
        RenderHeader();
        _ = RenderBodyAsync();
    }

    private void RenderHeader()
    {
        _top.Children.Clear();
        if (_message is not { } p) return;
        var from = Ui.Text(p.From.Display, 15, FontWeights.SemiBold);
        var header = new StackPanel();
        var line1 = Ui.Columns((Ui.Row(8, from, Ui.Text(p.From.Name.Length > 0 ? p.From.Email : "", 13, secondary: true)), Ui.Star),
                               (Ui.Text(p.Date is { } d ? Ui.Capitalize(Ui.LongDate(d)) : "", 13, secondary: true), Ui.Auto));
        header.Children.Add(line1);
        var subjectRow = Ui.Row(8, Ui.Text(p.Subject.Length > 0 ? p.Subject : "(senza oggetto)", 14));
        if (_flagged) subjectRow.Children.Add(Ui.Glyph("\uE7C1", 13, new SolidColorBrush(Color.FromRgb(0xE8, 0x8D, 0x14))).Tip("Contrassegnato").WithMargin(8, 0, 0, 0));
        if (p.Priority != MailPriority.Normal)
        {
            var high = p.Priority == MailPriority.High;
            var badge = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8, 0, 0, 0),
                                     Background = new SolidColorBrush(high ? Color.FromArgb(0x30, 0xD1, 0x34, 0x38) : Color.FromArgb(0x30, 0x80, 0x80, 0x80)),
                                     Child = Ui.Text(high ? "Priorità alta" : "Priorità bassa", 12, FontWeights.SemiBold) };
            subjectRow.Children.Add(badge);
        }
        header.Children.Add(subjectRow.WithMargin(0, 2, 0, 0));
        if (p.To.Count > 0) header.Children.Add(Ui.Text("A: " + string.Join(", ", p.To.Select(a => a.Display)), 13, secondary: true).WithMargin(0, 2, 0, 0));
        if (p.Cc.Count > 0) header.Children.Add(Ui.Text("Cc: " + string.Join(", ", p.Cc.Select(a => a.Display)), 13, secondary: true));
        var row = Ui.Columns((Ui.Avatar(p.From.Display, p.From.Email, 40).WithMargin(0, 0, 12, 0), Ui.Auto), (header, Ui.Star));
        row.Margin = new Thickness(16, 14, 16, 10);
        _top.Children.Add(row);

        if (_showReceipt && _model.PendingReceipt)
            _top.Children.Add(Notice(Ui.GMail, $"{p.From.Display} ha chiesto una conferma di lettura.",
                Ui.Button("Non inviare", () => { _model.AnswerReceipt(false); Show(_message, _flagged, _showReceipt); }),
                Ui.Button("Invia conferma", () => { _model.AnswerReceipt(true); Show(_message, _flagged, _showReceipt); }, primary: true)));

        if (HasRemoteContent(p) && _model.Settings.BlockRemoteImages && !_showRemote)
            _top.Children.Add(Notice(Ui.GShield, "Le immagini remote sono bloccate per proteggere la tua privacy.",
                Ui.Button("Mostra immagini", () => { _showRemote = true; RenderHeader(); _ = RenderBodyAsync(); })));

        var files = p.Attachments.Where(a => !a.IsInline).ToList();
        if (files.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(16, 0, 16, 10) };
            foreach (var a in files) wrap.Children.Add(AttachmentChip(a));
            _top.Children.Add(wrap);
        }
    }

    private static Border Notice(string glyph, string text, params UIElement[] buttons)
    {
        var content = Ui.Columns((Ui.Glyph(glyph, 14).Res(TextBlock.ForegroundProperty, "InbooxAccentBrush").WithMargin(0, 0, 10, 0), Ui.Auto),
                                 (Ui.Text(text, 13, wrap: true), Ui.Star), (Ui.Row(8, buttons).WithMargin(12, 0, 0, 0), Ui.Auto));
        var b = new Border { Child = content, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(16, 0, 16, 10), CornerRadius = new CornerRadius(6) };
        b.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush");
        return b;
    }

    private FrameworkElement AttachmentChip(MailAttachment a)
    {
        var isCalendar = a.MimeType == "text/calendar" || a.FileName.EndsWith(".ics", StringComparison.OrdinalIgnoreCase);
        var isContact = a.FileName.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase);
        var glyph = isCalendar ? Ui.GCalendar : a.MimeType.StartsWith("image/") ? "\uEB9F" : Ui.GAttach;
        var b = Ui.MenuButton(glyph, a.FileName, () =>
        {
            var items = new List<object> { Ui.Item("Apri", () => Open(a)), Ui.Item("Salva con nome…", () => SaveAs(a), Ui.GSave) };
            if (isCalendar) items.Add(Ui.Item("Aggiungi al calendario", () => _model.ImportEvents(a.Data), Ui.GCalendar));
            if (isContact) items.Add(Ui.Item("Aggiungi ai contatti", () => _model.ImportContacts(a.Data), Ui.GContact));
            return items;
        }, $"{a.FileName}  ·  {Ui.Bytes(a.Data.Length)}");
        b.Margin = new Thickness(0, 0, 8, 6);
        return b;
    }

    private void Open(MailAttachment a) => AttachmentOpener.Open(a.Data, a.FileName);

    private void SaveAs(MailAttachment a)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = a.FileName };
        if (dialog.ShowDialog() == true) { try { File.WriteAllBytes(dialog.FileName, a.Data); } catch (Exception e) { _model.Report(e); } }
    }

    private static bool HasRemoteContent(ParsedMessage p) =>
        p.HtmlBody is { } html && (Regex.IsMatch(html, "src\\s*=\\s*[\"']?https?:", RegexOptions.IgnoreCase) || Regex.IsMatch(html, "url\\(\\s*[\"']?https?:", RegexOptions.IgnoreCase));

    /// <summary>HTML del messaggio: niente JavaScript, link aperti nel browser, contenuti remoti bloccabili, tema chiaro o scuro.</summary>
    public static string PrepareHtml(ParsedMessage p, bool blockRemote)
    {
        var body = p.HtmlBody;
        if (string.IsNullOrWhiteSpace(body))
            body = "<div style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(p.PlainText.Length > 0 ? p.PlainText : "(messaggio vuoto)") + "</div>";
        foreach (var a in p.Attachments.Where(a => !string.IsNullOrEmpty(a.ContentId)))
            body = body.Replace("cid:" + a.ContentId, $"data:{a.MimeType};base64,{Convert.ToBase64String(a.Data)}");
        return Wrap(body, blockRemote);
    }

    /// <summary>Un frammento HTML diventa una pagina con lo stile e il tema dell'app, senza JavaScript.</summary>
    public static string Wrap(string body, bool blockRemote)
    {
        var policy = blockRemote
            ? "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:\">"
            : "<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'\">";
        // Le email impaginate con sfondi propri restano su carta chiara; quelle semplici seguono il tema di Windows.
        var designed = Regex.IsMatch(body, "bgcolor\\s*=|background(-color)?\\s*:\\s*(?!transparent|none|inherit)", RegexOptions.IgnoreCase);
        var light = Theme.ToHex(Theme.Readable(Theme.Accent, false));
        var dark = Theme.ToHex(Theme.Readable(Theme.Accent, true));
        var common = "body{font-family:'Segoe UI Variable Text','Segoe UI',sans-serif;font-size:14px;line-height:1.5;margin:18px 20px;word-wrap:break-word}img{max-width:100%;height:auto}blockquote{margin:0 0 0 8px;padding-left:10px;border-left:2px solid rgba(128,128,128,.4);opacity:.85}";
        var theme = designed
            ? $":root{{color-scheme:light}}html{{background:#fff}}body{{color:#1b1b1b}}a{{color:{light}}}"
            : $":root{{color-scheme:light dark}}html,body{{background:transparent}}body{{color:CanvasText}}a{{color:{light}}}" +
              $"@media (prefers-color-scheme:dark){{body *{{color:inherit !important;background-color:transparent !important;border-color:rgba(128,128,128,.4) !important}}a,a *{{color:{dark} !important}}}}";
        return $"<!doctype html><html><head><meta charset=\"utf-8\">{policy}<style>{common}{theme}</style></head><body>{body}</body></html>";
    }

    private async Task<WebView2?> WebAsync()
    {
        if (_web is not null || _webFailed) return _web;
        try
        {
            var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
            _bodyHost.Child = web;
            await web.EnsureCoreWebView2Async(await SharedEnvironment());
            var s = web.CoreWebView2.Settings;
            s.IsScriptEnabled = false;
            s.AreDevToolsEnabled = false;
            s.IsStatusBarEnabled = false;
            s.AreDefaultContextMenusEnabled = true;
            s.IsZoomControlEnabled = true;
            web.CoreWebView2.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto;
            web.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };
            web.CoreWebView2.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
            _web = web;
        }
        catch (Exception e)
        {
            // Senza WebView2 si mostra comunque il testo del messaggio.
            Log.Write(e);
            _webFailed = true;
            _web = null;
        }
        return _web;
    }

    public static Task<CoreWebView2Environment> SharedEnvironment() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(Paths.Local, "WebView2"));

    public static void OpenExternal(string uri)
    {
        if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    private async Task RenderBodyAsync()
    {
        if (_message is not { } p) { _bodyHost.Visibility = Visibility.Collapsed; return; }
        _bodyHost.Visibility = Visibility.Visible;
        var web = await WebAsync();
        if (!ReferenceEquals(p, _message)) return;
        if (web is null)
        {
            _bodyHost.Child = new TextBox { Text = p.PlainText, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(16), FontSize = 14, Background = Brushes.Transparent };
            return;
        }
        var html = PrepareHtml(p, _model.Settings.BlockRemoteImages && !_showRemote);
        if (Encoding.UTF8.GetByteCount(html) < 1_500_000) web.NavigateToString(html);
        else
        {
            // I messaggi molto grandi passano da un file temporaneo (NavigateToString ha un limite di 2 MB).
            var file = Path.Combine(Paths.Local, "vista.html");
            await File.WriteAllTextAsync(file, html);
            web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
        }
    }
}

/// <summary>Anteprima di codice HTML scritto dall'utente (firme e messaggi HTML): niente JavaScript, link aperti nel browser.</summary>
public sealed class HtmlPreview : Border
{
    private WebView2? _web;
    private bool _failed, _starting;
    private string? _pending, _shown;
    private readonly System.Windows.Threading.DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly string _file = Path.Combine(Paths.Local, $"anteprima-{Guid.NewGuid():N}.html");

    public HtmlPreview()
    {
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = RenderAsync(); };
        Unloaded += (_, _) => { try { File.Delete(_file); } catch { } };
    }

    /// <summary>Mostra un frammento HTML; gli aggiornamenti ravvicinati (mentre si scrive) vengono raggruppati.</summary>
    public void Show(string fragment)
    {
        _pending = MessageView.Wrap(fragment, blockRemote: false);
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task RenderAsync()
    {
        if (_pending is null || _pending == _shown) return;
        if (_web is null)
        {
            if (_failed || _starting) return;
            _starting = true;
            try
            {
                var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
                Child = web;
                await web.EnsureCoreWebView2Async(await MessageView.SharedEnvironment());
                var s = web.CoreWebView2.Settings;
                s.IsScriptEnabled = false;
                s.AreDevToolsEnabled = false;
                s.IsStatusBarEnabled = false;
                web.CoreWebView2.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto;
                web.CoreWebView2.NavigationStarting += (_, e) =>
                {
                    if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Cancel = true;
                        MessageView.OpenExternal(e.Uri);
                    }
                };
                web.CoreWebView2.NewWindowRequested += (_, e) => { e.Handled = true; MessageView.OpenExternal(e.Uri); };
                _web = web;
            }
            catch (Exception e)
            {
                Log.Write(e);
                _failed = true;
                Child = Ui.Text("Anteprima non disponibile: manca Microsoft Edge WebView2.", 12, secondary: true, wrap: true).WithMargin(10, 8, 10, 8);
                return;
            }
            finally { _starting = false; }
        }
        var html = _pending;
        _shown = html;
        if (Encoding.UTF8.GetByteCount(html) < 1_500_000) _web.NavigateToString(html);
        else
        {
            await File.WriteAllTextAsync(_file, html);
            _web.CoreWebView2.Navigate(new Uri(_file).AbsoluteUri);
        }
    }
}

/// <summary>Un messaggio .eml aperto da file: lettura, allegati, risposta e copia nell'archivio.</summary>
public sealed class EmlWindow : Window
{
    public static void Choose()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "Messaggi di posta (*.eml)|*.eml|Tutti i file|*.*", Title = "Scegli uno o più messaggi .eml da aprire" };
        if (d.ShowDialog() == true) foreach (var f in d.FileNames) new EmlWindow(f).Show();
    }

    public EmlWindow(string path)
    {
        var model = App.Model;
        Title = Path.GetFileName(path);
        Width = 900; Height = 740; MinWidth = 560; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Inbooox.png")); } catch { }
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Loaded += (_, _) => Native.ApplyWindowTheme(this);

        ParsedMessage? parsed = null;
        try { var raw = File.ReadAllBytes(path); if (raw.Length > 0) parsed = new ParsedMessage(raw); }
        catch (Exception e) { Log.Write(e); }
        if (parsed is null)
        {
            Content = Ui.Empty(Ui.GWarning, "Impossibile aprire il messaggio", "Il file non esiste più o non è un messaggio di posta.");
            return;
        }
        Title = (parsed.Subject.Length > 0 ? parsed.Subject : "(senza oggetto)") + " — " + Path.GetFileName(path);
        var view = new MessageView();
        view.Show(parsed);
        void Reply(ReplyKind kind)
        {
            if (model.ReplyDraft(kind, parsed) is { } d) new ComposeWindow(d) { Owner = this }.Show();
            else model.Say("Aggiungi prima un account per rispondere.", true);
        }
        var commands = Ui.Row(4,
            Ui.Button("Rispondi", () => Reply(ReplyKind.Reply), Ui.GReply),
            Ui.Button("Inoltra", () => Reply(ReplyKind.Forward), Ui.GForward),
            Ui.Button("Salva nell'archivio", () => model.ImportMail([path]), Ui.GArchive),
            Ui.Button("Mostra in Esplora file", () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""), Ui.GFolder));
        commands.Margin = new Thickness(16, 12, 16, 12);
        // Esiti (archivio, invio) mostrati qui: questa finestra può essere aperta senza quella principale.
        var status = Ui.Text("", 13, secondary: true, wrap: true);
        void OnBanner(Banner b) => Dispatcher.Invoke(() => status.Text = b.Text);
        model.BannerShown += OnBanner;
        Closed += (_, _) => model.BannerShown -= OnBanner;
        var top = Ui.Columns((commands, Ui.Auto), (status.WithMargin(8, 0, 16, 0), Ui.Star));
        top.VerticalAlignment = VerticalAlignment.Center;
        Content = Ui.Rows((top, Ui.Auto), (Ui.Divider(), Ui.Auto), (view, Ui.Star));
    }
}

/// <summary>Apre un allegato con l'app predefinita per la sua estensione; se non ce n'è una, chiede a Windows con quale app aprirlo.</summary>
public static class AttachmentOpener
{
    public static void Open(byte[] data, string fileName)
    {
        string path;
        try
        {
            var dir = Path.Combine(Paths.Local, "allegati", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var name = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
            path = Path.Combine(dir, name.Length > 0 ? name : "allegato");
            File.WriteAllBytes(path, data);
        }
        catch (Exception e) { App.Model.Report(e); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode is 1155 or 1156)
        {
            // Nessuna app associata all'estensione: si apre la finestra "Apri con" di Windows.
            try { Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}") { UseShellExecute = false }); }
            catch (Exception inner) { App.Model.Report(inner); }
        }
        catch (Exception e) { App.Model.Report(e); }
    }
}
