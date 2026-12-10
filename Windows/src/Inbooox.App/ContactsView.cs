using System.IO;
using System.Windows;
using System.Windows.Controls;
using Inbooox.Core;

namespace Inbooox.App;

/// <summary>Contatti: elenco con ricerca a sinistra, scheda modificabile a destra.</summary>
public sealed class ContactsView : Grid
{
    private readonly AppModel _model = App.Model;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
    private readonly TextBox _search = Ui.Field(placeholder: "Cerca nei contatti");
    private readonly CheckBox _showAuto = new() { Content = "Mostra quelli raccolti dalla posta", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
    private readonly ContentControl _detail = new();
    private readonly TextBlock _title = Ui.Title("Contatti", 22);
    private readonly TextBlock _subtitle = Ui.Caption("", false);
    private bool _loading;

    public ContactsView()
    {
        var commands = Ui.Row(4,
            Ui.MenuButton(Ui.GMore, "Importa o esporta", () =>
            [
                Ui.Item("Importa da file .vcf…", Import, Ui.GImport),
                Ui.Item("Esporta in .vcf…", Export, Ui.GExport, Filtered().Count > 0),
            ]),
            Ui.Button("Nuovo contatto", () =>
            {
                var c = new Contact { Name = "Nuovo contatto" };
                _model.Save(c);
                Select(c.Id);
            }, Ui.GAdd, primary: true).WithMargin(8, 0, 0, 0));
        var top = Ui.Columns((Ui.Column(0, _title, _subtitle), Ui.Star), (commands, Ui.Auto));
        top.Margin = new Thickness(20, 12, 16, 10);

        _search.TextChanged += (_, _) => RenderList();
        _showAuto.Click += (_, _) => RenderList();
        _list.SelectionChanged += (_, _) => { if (!_loading) RenderDetail(); };
        var left = Ui.Rows((Ui.Column(0, _search, _showAuto).WithMargin(12, 12, 12, 8), Ui.Auto), (_list, Ui.Star));
        var leftPane = new Border { Child = left };
        leftPane.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        var body = Ui.Columns((leftPane, Ui.Px(320)), (Ui.Divider(true), Ui.Px(1)), (_detail, Ui.Star));
        Children.Add(Ui.Rows((top, Ui.Auto), (Ui.Divider(), Ui.Auto), (body, Ui.Star)));
        _model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppModel.Contacts)) RenderList(); };
        RenderList();
    }

    private List<Contact> Filtered()
    {
        var q = _search.Text.Trim().ToLowerInvariant();
        return _model.Contacts.Where(c => (_showAuto.IsChecked == true || !c.IsAuto) &&
            (q.Length == 0 || c.Name.ToLowerInvariant().Contains(q) || c.Email.ToLowerInvariant().Contains(q) || c.Company.ToLowerInvariant().Contains(q))).ToList();
    }

    private void Select(string id)
    {
        foreach (var item in _list.Items.OfType<ListBoxItem>()) if ((string)item.Tag == id) { _list.SelectedItem = item; item.BringIntoView(); }
    }

    private void RenderList()
    {
        var selected = (_list.SelectedItem as ListBoxItem)?.Tag as string;
        var contacts = Filtered();
        _subtitle.Text = contacts.Count == 1 ? "1 contatto" : $"{contacts.Count} contatti";
        _loading = true;
        _list.Items.Clear();
        foreach (var c in contacts)
        {
            var info = Ui.Column(0, Ui.Text(c.Display, 14, FontWeights.SemiBold));
            if (c.Name.Length > 0 && c.Email.Length > 0) info.Children.Add(Ui.Caption(c.Email, false));
            var row = Ui.Columns((Ui.Avatar(c.Display, c.Email.Length > 0 ? c.Email : c.Name, 32).WithMargin(0, 0, 10, 0), Ui.Auto), (info, Ui.Star),
                                 (c.IsAuto ? Ui.Glyph("", 12).Res(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush").Tip("Raccolto dalla posta") : new TextBlock(), Ui.Auto));
            _list.Items.Add(new ListBoxItem { Content = row, Tag = c.Id, Padding = new Thickness(10, 6, 10, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        _loading = false;
        if (selected is not null) Select(selected);
        if (_list.SelectedItem is null) RenderDetail();
    }

    private void RenderDetail()
    {
        if ((_list.SelectedItem as ListBoxItem)?.Tag is not string id || _model.Contacts.FirstOrDefault(c => c.Id == id) is not { } original)
        {
            _detail.Content = _model.Contacts.Count == 0
                ? Ui.Empty(Ui.GPeople, "Nessun contatto", "I mittenti della tua posta compariranno qui da soli.")
                : Ui.Empty(Ui.GContact, "Seleziona un contatto", "");
            return;
        }
        var c = original.Clone();
        TextBox F(string value, string label) { var t = Ui.Field(value); Ui.AutomationName(t, label); return t; }
        var name = F(c.Name, "Nome"); var email = F(c.Email, "Email"); var phone = F(c.Phone, "Telefono"); var company = F(c.Company, "Azienda");
        var notes = Ui.Field(c.Notes, multiline: true);
        notes.Height = 110;
        var write = Ui.Button("Scrivi", () => Compose.New(new EmailAddress(name.Text.Trim(), email.Text.Trim()).Full), Ui.GEdit);
        write.IsEnabled = c.Email.Length > 0;
        var header = Ui.Columns((Ui.Avatar(c.Display, c.Email.Length > 0 ? c.Email : c.Name, 64).WithMargin(0, 0, 16, 0), Ui.Auto),
                                (Ui.Column(2, Ui.Title(c.Display.Length > 0 ? c.Display : "Senza nome", 24),
                                           Ui.Caption(c.IsAuto ? "Raccolto dalla posta: salvalo per tenerlo in rubrica." : "")), Ui.Star), (write, Ui.Auto));
        var form = Ui.Column(12, Ui.Labeled("Nome", name), Ui.Labeled("Email", email), Ui.Labeled("Telefono", phone), Ui.Labeled("Azienda", company), Ui.Labeled("Note", notes));
        var buttons = Ui.Columns((Ui.Button("Elimina", () =>
        {
            if (Ui.Confirm("Eliminare il contatto?", $"\"{c.Display}\" verrà tolto dalla rubrica.", "Elimina")) _model.Delete(original);
        }, Ui.GDelete, danger: true), Ui.Auto), (new Border(), Ui.Star), (Ui.Button("Salva", () =>
        {
            c.Name = name.Text.Trim(); c.Email = email.Text.Trim(); c.Phone = phone.Text.Trim(); c.Company = company.Text.Trim(); c.Notes = notes.Text; c.IsAuto = false;
            _model.Save(c);
            _model.Say("Contatto salvato.");
            Select(c.Id);
        }, Ui.GSave, primary: true), Ui.Auto));
        var page = Ui.Column(20, header, Ui.Card(form), buttons);
        page.Margin = new Thickness(32, 24, 32, 24);
        page.MaxWidth = 640;
        page.HorizontalAlignment = HorizontalAlignment.Left;
        _detail.Content = Ui.Scroll(page);
    }

    private void Import()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Contatti (*.vcf)|*.vcf|Tutti i file|*.*" };
        if (d.ShowDialog() == true) _model.ImportContacts(File.ReadAllBytes(d.FileName));
    }

    private void Export()
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = "Contatti Inbooox.vcf", Filter = "Contatti (*.vcf)|*.vcf" };
        if (d.ShowDialog() != true) return;
        var list = Filtered();
        try { File.WriteAllText(d.FileName, VCard.Export(list)); _model.Say($"Esportati {list.Count} contatti."); } catch (Exception e) { _model.Report(e); }
    }
}
