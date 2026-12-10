using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Inbooox.Core;

namespace Inbooox.App;

/// <summary>Calendario: agenda del giorno a sinistra, mese o settimana a destra.</summary>
public sealed class CalendarView : Grid
{
    private readonly AppModel _model = App.Model;
    private DateTime _anchor = DateTime.Today;
    private DateTime _selected = DateTime.Today;
    private bool _week;
    private readonly ContentControl _grid = new();
    private readonly ContentControl _agenda = new();
    private readonly TextBlock _title = Ui.Title("", 22);
    private readonly StackPanel _commands = new() { Orientation = Orientation.Horizontal };

    public CalendarView()
    {
        var top = Ui.Columns((_title, Ui.Star), (_commands, Ui.Auto));
        top.Margin = new Thickness(20, 12, 16, 10);
        var agendaPane = new Border { Child = _agenda, Width = 290 };
        agendaPane.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        var body = Ui.Columns((agendaPane, Ui.Px(290)), (Ui.Divider(true), Ui.Px(1)), (_grid, Ui.Star));
        Children.Add(Ui.Rows((top, Ui.Auto), (Ui.Divider(), Ui.Auto), (body, Ui.Star)));
        _model.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AppModel.Events) or "Accent") Render(); };
        Render();
    }

    private static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private List<CalendarEvent> EventsOn(DateTime day) =>
        _model.Events.Where(e => e.OccursOn(day)).OrderBy(e => e.AllDay ? 0 : 1).ThenBy(e => e.Start).ToList();

    private void Step(int direction)
    {
        if (_week) { _selected = _selected.AddDays(7 * direction); _anchor = _selected; }
        else _anchor = _anchor.AddMonths(direction);
        Render();
    }

    private void NewEvent()
    {
        var hour = Math.Min(DateTime.Now.Hour + 1, 22);
        var start = _selected.Date.AddHours(hour);
        Edit(new CalendarEvent { Id = "", Start = start, End = start.AddHours(1) });
    }

    private void Edit(CalendarEvent e) => EventEditor.Show(e);

    private void Render()
    {
        _title.Text = Ui.Capitalize((_week ? _selected : _anchor).ToString("MMMM yyyy", Ui.It));
        _commands.Children.Clear();
        _commands.Children.Add(Ui.Button("Oggi", () => { _anchor = DateTime.Today; _selected = DateTime.Today; Render(); }).WithMargin(0, 0, 8, 0));
        _commands.Children.Add(Ui.IconButton(Ui.GLeft, _week ? "Settimana precedente" : "Mese precedente", () => Step(-1)));
        _commands.Children.Add(Ui.IconButton(Ui.GRight, _week ? "Settimana successiva" : "Mese successivo", () => Step(1)));
        foreach (var (week, label) in new[] { (false, "Mese"), (true, "Settimana") })
        {
            var t = new ToggleButton { Content = label, IsChecked = _week == week, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(week ? 0 : 8, 0, 0, 0) };
            t.Click += (_, _) => { _week = week; Render(); };
            _commands.Children.Add(t);
        }
        _commands.Children.Add(Ui.MenuButton(Ui.GMore, "Importa o esporta", () =>
        [
            Ui.Item("Importa da file .ics…", Import, Ui.GImport),
            Ui.Item("Esporta tutto in .ics…", Export, Ui.GExport, _model.Events.Count > 0),
        ]).WithMargin(8, 0, 0, 0));
        _commands.Children.Add(Ui.Button("Nuovo evento", NewEvent, Ui.GAdd, primary: true).WithMargin(8, 0, 0, 0));

        RenderGrid();
        RenderAgenda();
    }

    private void RenderGrid()
    {
        var days = new List<DateTime>();
        if (_week) { var s = WeekStart(_selected); for (var i = 0; i < 7; i++) days.Add(s.AddDays(i)); }
        else { var s = WeekStart(new DateTime(_anchor.Year, _anchor.Month, 1)); for (var i = 0; i < 42; i++) days.Add(s.AddDays(i)); }

        var headers = new UniformGrid { Columns = 7, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var name in new[] { "LUN", "MAR", "MER", "GIO", "VEN", "SAB", "DOM" })
        {
            var t = Ui.Text(name, 11, FontWeights.SemiBold, secondary: true);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            headers.Children.Add(t);
        }
        var cells = new UniformGrid { Columns = 7, Rows = days.Count / 7 };
        foreach (var day in days) cells.Children.Add(Cell(day));
        _grid.Content = Ui.Rows((headers, Ui.Auto), (Ui.Divider(), Ui.Auto), (cells, Ui.Star));
    }

    private Border Cell(DateTime day)
    {
        var inMonth = _week || day.Month == _anchor.Month;
        var today = day.Date == DateTime.Today;
        var selected = day.Date == _selected.Date;
        var number = Ui.Text(day.Day.ToString(), 13, today ? FontWeights.Bold : FontWeights.Normal, secondary: !inMonth);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        var badge = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = number, HorizontalAlignment = HorizontalAlignment.Left };
        if (today) { badge.SetResourceReference(Border.BackgroundProperty, "InbooxAccentFillBrush"); number.Foreground = Brushes.White; }
        var stack = new StackPanel { Margin = new Thickness(6) };
        stack.Children.Add(badge);
        var events = EventsOn(day);
        var limit = _week ? 14 : 3;
        foreach (var e in events.Take(limit))
        {
            var color = Theme.PaletteColor(e.ColorIndex);
            var label = Ui.Row(4, Ui.Text(e.AllDay ? "" : e.Start.ToString("HH:mm"), 11, secondary: true), Ui.Text(e.Title, 12, FontWeights.SemiBold));
            var chip = new Border { Child = label, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 4, 2), Margin = new Thickness(0, 2, 0, 0), Cursor = Cursors.Hand,
                                    Background = new SolidColorBrush(Color.FromArgb((byte)(e.AllDay ? 0x60 : 0x30), color.R, color.G, color.B)) };
            chip.MouseLeftButtonUp += (_, args) => { args.Handled = true; Edit(e); };
            Ui.AutomationName(chip, e.Title);
            stack.Children.Add(chip);
        }
        if (events.Count > limit) stack.Children.Add(Ui.Caption($"+{events.Count - limit} altri"));
        var cell = new Border { Child = stack, BorderThickness = new Thickness(0, 0, 1, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        cell.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        if (selected) cell.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush");
        cell.MouseLeftButtonUp += (_, e) => { _selected = day; if (e.ClickCount == 2) NewEvent(); else Render(); };
        cell.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { _selected = day; NewEvent(); } };
        Ui.AutomationName(cell, day.ToString("dddd d MMMM", Ui.It) + (events.Count > 0 ? $", {events.Count} eventi" : ""));
        return cell;
    }

    private void RenderAgenda()
    {
        var events = EventsOn(_selected);
        var list = new StackPanel { Margin = new Thickness(16, 8, 16, 16) };
        list.Children.Add(Ui.Title(Ui.Capitalize(_selected.ToString("dddd d MMMM", Ui.It)), 17));
        list.Children.Add(Ui.Caption(events.Count == 0 ? "Nessun evento" : events.Count == 1 ? "1 evento" : $"{events.Count} eventi").WithMargin(0, 0, 0, 12));
        if (events.Count == 0)
        {
            list.Children.Add(Ui.Text("Giornata libera", 14, secondary: true).WithMargin(0, 24, 0, 8));
            list.Children.Add(Ui.Button("Aggiungi un evento", NewEvent, Ui.GAdd));
        }
        foreach (var e in events)
        {
            var color = Theme.PaletteColor(e.ColorIndex);
            var details = Ui.Column(2, Ui.Text(e.Title, 14, FontWeights.SemiBold, wrap: true),
                                    Ui.Caption(e.AllDay ? "Tutto il giorno" : $"{e.Start:HH:mm} – {e.End:HH:mm}"));
            if (e.Location.Length > 0) details.Children.Add(Ui.Caption("\U0001F4CD " + e.Location));
            var card = new Border { Child = Ui.Columns((new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(color), Margin = new Thickness(0, 0, 10, 0) }, Ui.Auto), (details, Ui.Star)),
                                    Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand,
                                    Background = new SolidColorBrush(Color.FromArgb(0x22, color.R, color.G, color.B)) };
            card.MouseLeftButtonUp += (_, _) => Edit(e);
            list.Children.Add(card);
        }
        _agenda.Content = Ui.Scroll(list);
    }

    private void Import()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Calendario (*.ics)|*.ics|Tutti i file|*.*" };
        if (d.ShowDialog() == true) _model.ImportEvents(File.ReadAllBytes(d.FileName));
    }

    private void Export()
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = "Calendario Inbooox.ics", Filter = "Calendario (*.ics)|*.ics" };
        if (d.ShowDialog() != true) return;
        try { File.WriteAllText(d.FileName, Ics.Export(_model.Events)); _model.Say("Calendario esportato."); } catch (Exception e) { _model.Report(e); }
    }
}

public static class EventEditor
{
    public static void Show(CalendarEvent original)
    {
        var model = App.Model;
        var e = original.Clone();
        var isNew = e.Id.Length == 0;
        var title = Ui.Field(e.Title);
        var allDay = new CheckBox { Content = "Tutto il giorno", IsChecked = e.AllDay };
        var startDate = new DatePicker { SelectedDate = e.Start.Date };
        var endDate = new DatePicker { SelectedDate = (e.AllDay ? e.End.AddDays(-1) : e.End).Date };
        var startTime = Ui.Field(e.Start.ToString("HH:mm"));
        var endTime = Ui.Field(e.End.ToString("HH:mm"));
        startTime.Width = endTime.Width = 80;
        var location = Ui.Field(e.Location);
        var notes = Ui.Field(e.Notes, multiline: true);
        notes.Height = 80;
        var colors = new StackPanel { Orientation = Orientation.Horizontal };
        void RenderColors()
        {
            colors.Children.Clear();
            for (var i = 0; i < Theme.Palette.Length; i++)
            {
                var index = i;
                var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand,
                                       Background = new SolidColorBrush(Theme.Palette[i]), BorderThickness = new Thickness(e.ColorIndex == i ? 3 : 0) };
                dot.SetResourceReference(Border.BorderBrushProperty, "TextFillColorPrimaryBrush");
                dot.MouseLeftButtonUp += (_, _) => { e.ColorIndex = index; RenderColors(); };
                colors.Children.Add(dot);
            }
        }
        RenderColors();
        var times = Ui.Row(12, Ui.Labeled("Inizio", Ui.Row(8, startDate, startTime)), Ui.Labeled("Fine", Ui.Row(8, endDate, endTime)));
        void Toggle() { startTime.Visibility = endTime.Visibility = allDay.IsChecked == true ? Visibility.Collapsed : Visibility.Visible; }
        allDay.Click += (_, _) => Toggle();
        Toggle();
        var error = Ui.Text("", 13, wrap: true);
        error.Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));
        Window? w = null;
        void Save()
        {
            static TimeSpan? Time(string s) => TimeSpan.TryParse(s.Trim(), Ui.It, out var t) && t < TimeSpan.FromDays(1) ? t : null;
            var sDate = startDate.SelectedDate ?? DateTime.Today;
            var eDate = endDate.SelectedDate ?? sDate;
            e.Title = title.Text.Trim().Length > 0 ? title.Text.Trim() : "(senza titolo)";
            e.AllDay = allDay.IsChecked == true;
            if (e.AllDay) { e.Start = sDate.Date; e.End = (eDate < sDate ? sDate : eDate).Date.AddDays(1); }
            else
            {
                if (Time(startTime.Text) is not { } st || Time(endTime.Text) is not { } et) { error.Text = "Scrivi gli orari nel formato 14:30."; return; }
                e.Start = sDate.Date + st;
                e.End = eDate.Date + et;
                if (e.End <= e.Start) e.End = e.Start.AddHours(1);
            }
            e.Location = location.Text.Trim();
            e.Notes = notes.Text;
            if (e.Id.Length == 0) e.Id = Guid.NewGuid().ToString();
            model.Save(e);
            w!.Close();
        }
        var buttons = new List<UIElement>();
        if (!isNew) buttons.Add(Ui.Button("Elimina", () => { model.Delete(original); w!.Close(); }, Ui.GDelete, danger: true));
        buttons.Add(Ui.Button("Annulla", () => w!.Close()));
        var save = Ui.Button("Salva", Save, primary: true);
        save.IsDefault = true;
        buttons.Add(save);
        w = Ui.Dialog(isNew ? "Nuovo evento" : "Modifica evento", Ui.Column(14,
            Ui.Title(isNew ? "Nuovo evento" : "Modifica evento"), Ui.Labeled("Titolo", title), allDay, times,
            Ui.Labeled("Luogo", location), Ui.Labeled("Note", notes), Ui.Labeled("Colore", colors), error, Ui.Buttons(buttons.ToArray())), 520);
        w.Loaded += (_, _) => title.Focus();
        w.ShowDialog();
    }
}
