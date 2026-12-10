using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Inbooox.Core;

namespace Inbooox.App;

/// <summary>Piccoli costruttori per l'interfaccia, scritta in C# per essere controllata dal compilatore.</summary>
public static class Ui
{
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Glifi di Segoe Fluent Icons.
    public const string GMail = "", GCalendar = "", GPeople = "", GContact = "", GLibrary = "",
        GSettings = "", GAdd = "", GCancel = "", GDelete = "", GRefresh = "", GSearch = "",
        GAttach = "", GSend = "", GSave = "", GEdit = "", GFolder = "", GFlag = "",
        GReply = "", GReplyAll = "", GForward = "", GMove = "", GUndo = "", GLeft = "",
        GRight = "", GMore = "", GCheck = "", GWarning = "", GDownload = "", GUpload = "",
        GArchive = "", GTag = "", GStar = "", GSent = "", GDraft = "", GSpam = "",
        GSync = "", GShield = "", GCompare = "", GImport = "", GExport = "", GPin = "",
        GOptions = "", GRead = "", GImage = "\ue91b", GCode = "\ue943";

    public static string RoleGlyph(FolderRole r) => r switch
    {
        FolderRole.Inbox => GMail, FolderRole.Starred => GStar, FolderRole.Sent => GSent, FolderRole.Drafts => GDraft,
        FolderRole.Archive => GArchive, FolderRole.Spam => GSpam, FolderRole.Trash => GDelete, _ => GFolder,
    };

    public static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");

    public static T Res<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    public static TextBlock Text(string text, double size = 14, FontWeight? weight = null, bool secondary = false, bool wrap = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
                                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (secondary) t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    public static TextBlock Title(string text, double size = 20) => Text(text, size, FontWeights.SemiBold);

    public static TextBlock Caption(string text, bool wrap = true) => Text(text, 12, secondary: true, wrap: wrap);

    public static TextBlock Glyph(string glyph, double size = 16, Brush? brush = null)
    {
        var t = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
                                HorizontalAlignment = HorizontalAlignment.Center };
        if (brush is not null) t.Foreground = brush;
        return t;
    }

    public static StackPanel Row(double spacing, params UIElement[] children) => Stack(Orientation.Horizontal, spacing, children);
    public static StackPanel Column(double spacing, params UIElement[] children) => Stack(Orientation.Vertical, spacing, children);

    public static StackPanel Stack(Orientation o, double spacing, params UIElement[] children)
    {
        var s = new StackPanel { Orientation = o };
        foreach (var c in children)
        {
            if (c is FrameworkElement fe && s.Children.Count > 0)
            {
                var m = fe.Margin;
                fe.Margin = o == Orientation.Horizontal ? new Thickness(m.Left + spacing, m.Top, m.Right, m.Bottom) : new Thickness(m.Left, m.Top + spacing, m.Right, m.Bottom);
            }
            s.Children.Add(c);
        }
        return s;
    }

    public static Button Button(string text, Action onClick, string? glyph = null, bool primary = false, bool danger = false)
    {
        var b = new Button { Content = glyph is null ? text : Row(8, Glyph(glyph, 14), Text(text, 14)), Padding = new Thickness(14, 6, 14, 6),
                             MinHeight = 32 };
        if (primary && Application.Current.TryFindResource("AccentButtonStyle") is Style accent) b.Style = accent;
        else if (primary) { b.SetResourceReference(Control.BackgroundProperty, "InbooxAccentFillBrush"); b.Foreground = Brushes.White; }
        if (danger) b.SetResourceReference(Control.ForegroundProperty, "SystemFillColorCriticalBrush");
        b.Click += (_, _) => onClick();
        AutomationName(b, text);
        return b;
    }

    /// <summary>Pulsante a sola icona per le barre dei comandi, con descrizione al passaggio del mouse e per l'accessibilità.</summary>
    public static Button IconButton(string glyph, string tooltip, Action onClick, double size = 16)
    {
        var b = new Button { Content = Glyph(glyph, size), Width = 40, Height = 36, Padding = new Thickness(0), ToolTip = tooltip,
                             Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        b.Click += (_, _) => onClick();
        AutomationName(b, tooltip);
        return b;
    }

    public static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    /// <summary>Pulsante che apre un menu a tendina.</summary>
    public static Button MenuButton(string glyph, string tooltip, Func<IEnumerable<object>> items, string? text = null)
    {
        var b = text is null ? IconButton(glyph, tooltip, () => { }) : Button(text, () => { }, glyph);
        b.ToolTip = tooltip;
        b.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom };
            foreach (var item in items()) menu.Items.Add(item);
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Nessuna voce", IsEnabled = false });
            menu.IsOpen = true;
        };
        return b;
    }

    public static MenuItem Item(string header, Action onClick, string? glyph = null, bool enabled = true)
    {
        var m = new MenuItem { Header = header, IsEnabled = enabled };
        if (glyph is not null) m.Icon = Glyph(glyph, 14);
        m.Click += (_, _) => onClick();
        return m;
    }

    public static Border Card(UIElement child, double padding = 16, double radius = 8)
    {
        var b = new Border { Child = child, Padding = new Thickness(padding), CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return b;
    }

    public static Rectangle Divider(bool vertical = false)
    {
        var r = vertical ? new Rectangle { Width = 1 } : new Rectangle { Height = 1 };
        r.SetResourceReference(Shape.FillProperty, "DividerStrokeColorDefaultBrush");
        return r;
    }

    public static TextBox Field(string text = "", string placeholder = "", bool multiline = false)
    {
        var t = new TextBox { Text = text, MinHeight = 32, VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center };
        if (multiline) { t.AcceptsReturn = true; t.TextWrapping = TextWrapping.Wrap; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        if (placeholder.Length > 0) { t.ToolTip = placeholder; AutomationName(t, placeholder); }
        return t;
    }

    /// <summary>Etichetta sopra un campo, come nei moduli di Windows 11.</summary>
    public static StackPanel Labeled(string label, UIElement field) => Column(4, Text(label, 13), field);

    public static Border Avatar(string name, string seed, double size = 36)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => w.FirstOrDefault(char.IsLetterOrDigit));
        var initials = new string(words.Where(c => c != default).ToArray()).ToUpperInvariant();
        if (initials.Length == 0) initials = "?";
        var color = Theme.ColorFor(seed);
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Color.FromArgb(0x33, color.R, color.G, color.B)),
            Child = new TextBlock { Text = initials, FontSize = size * 0.38, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(color),
                                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    public static Ellipse Dot(Color color, double size = 8) => new() { Width = size, Height = size, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center };

    public static ScrollViewer Scroll(UIElement content) =>
        new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    public static Grid Columns(params (UIElement Element, GridLength Width)[] cols)
    {
        var g = new Grid();
        for (var i = 0; i < cols.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = cols[i].Width });
            Grid.SetColumn(cols[i].Element, i);
            g.Children.Add(cols[i].Element);
        }
        return g;
    }

    public static Grid Rows(params (UIElement Element, GridLength Height)[] rows)
    {
        var g = new Grid();
        for (var i = 0; i < rows.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = rows[i].Height });
            Grid.SetRow(rows[i].Element, i);
            g.Children.Add(rows[i].Element);
        }
        return g;
    }

    public static readonly GridLength Auto = GridLength.Auto, Star = new(1, GridUnitType.Star);
    public static GridLength Px(double v) => new(v);

    public static FrameworkElement Empty(string glyph, string title, string message)
    {
        var s = Column(8, Glyph(glyph, 36).Res(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush"), Title(title, 18), Caption(message));
        s.HorizontalAlignment = HorizontalAlignment.Center;
        s.VerticalAlignment = VerticalAlignment.Center;
        foreach (var c in s.Children.OfType<TextBlock>()) { c.HorizontalAlignment = HorizontalAlignment.Center; c.TextAlignment = TextAlignment.Center; }
        s.MaxWidth = 380;
        return s;
    }

    public static string ListDate(DateTime utc)
    {
        var d = utc.ToLocalTime();
        var today = DateTime.Today;
        if (d.Date == today) return d.ToString("HH:mm", It);
        if (d.Date == today.AddDays(-1)) return "Ieri";
        if ((today - d.Date).TotalDays is >= 0 and < 6) return d.ToString("ddd", It);
        return d.Year == today.Year ? d.ToString("d MMM", It) : d.ToString("dd/MM/yy", It);
    }

    public static string LongDate(DateTime utc) => utc.ToLocalTime().ToString("dddd d MMMM yyyy, HH:mm", It);
    public static string Stamp(DateTime utc) => utc.ToLocalTime().ToString("d MMMM yyyy, HH:mm", It);

    public static string Bytes(long n)
    {
        string[] units = ["byte", "KB", "MB", "GB", "TB"];
        double v = n; var i = 0;
        while (v >= 1000 && i < units.Length - 1) { v /= 1000; i++; }
        return i == 0 ? $"{n} byte" : $"{v.ToString(v < 10 ? "0.#" : "0", It)} {units[i]}";
    }

    public static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], It) + s[1..];

    /// <summary>Finestra di dialogo modale con contenuto e pulsanti in basso a destra, nello stile di Windows 11.</summary>
    public static Window Dialog(string title, UIElement content, double width = 480)
    {
        var w = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Owner = Application.Current.MainWindow,
            Content = new Border { Padding = new Thickness(24), Child = content },
        };
        w.SetResourceReference(Window.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        w.Loaded += (_, _) => Native.ApplyWindowTheme(w);
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        return w;
    }

    /// <summary>Riga di pulsanti allineata a destra.</summary>
    public static StackPanel Buttons(params UIElement[] buttons)
    {
        var r = Row(8, buttons);
        r.HorizontalAlignment = HorizontalAlignment.Right;
        r.Margin = new Thickness(0, 20, 0, 0);
        return r;
    }

    public static bool Confirm(string title, string message, string action, bool destructive = true)
    {
        var result = MessageBox.Show(Application.Current.MainWindow, message + "\n\nVuoi procedere?", title, MessageBoxButton.YesNo,
                                     destructive ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    public static string? Prompt(string title, string label, string initial = "")
    {
        var field = Field(initial);
        string? result = null;
        Window? w = null;
        var ok = Button("Salva", () => { result = field.Text.Trim(); w!.Close(); }, primary: true);
        ok.IsDefault = true;
        w = Dialog(title, Column(0, Title(title), Labeled(label, field).WithMargin(0, 16, 0, 0), Buttons(Button("Annulla", () => w!.Close()), ok)), 420);
        w.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        w.ShowDialog();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    public static T WithMargin<T>(this T e, double l, double t, double r, double b) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }
    public static T Tip<T>(this T e, string tip) where T : FrameworkElement { e.ToolTip = tip; return e; }
}

/// <summary>Barra del titolo scura e materiale Mica su Windows 11.</summary>
public static class Native
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void ApplyWindowTheme(Window w)
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var dark = Theme.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
        catch { }
    }
}
