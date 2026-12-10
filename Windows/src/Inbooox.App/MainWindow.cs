using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Inbooox.App;

/// <summary>Finestra principale: barra di navigazione a sinistra (come Posta e Outlook su Windows 11) e la sezione scelta.</summary>
public sealed class MainWindow : Window
{
    private readonly AppModel _model = App.Model;
    private readonly ContentControl _host = new();
    private readonly StackPanel _rail = new();
    private readonly Border _banner = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<Module, FrameworkElement> _views = [];
    private readonly DispatcherTimer _bannerTimer = new();

    private static readonly (Module Module, string Glyph, string Title)[] Modules =
    [
        (Module.Mail, Ui.GMail, "Posta"), (Module.Calendar, Ui.GCalendar, "Calendario"),
        (Module.Contacts, Ui.GPeople, "Contatti"), (Module.Archive, Ui.GLibrary, "Archivio"),
    ];

    public MainWindow()
    {
        Title = "Inbooox";
        Width = 1320; Height = 820; MinWidth = 980; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Inbooox.png")); } catch { }
        SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");

        var settings = Ui.IconButton(Ui.GSettings, "Impostazioni (Ctrl+,)", OpenSettings, 18);
        settings.Width = 52; settings.Height = 44;
        var openEml = Ui.IconButton(Ui.GImport, "Apri un messaggio .eml (Ctrl+O)", EmlWindow.Choose, 18);
        openEml.Width = 52; openEml.Height = 44;
        var railGrid = Ui.Rows((_rail, Ui.Star), (openEml, Ui.Auto), (settings.WithMargin(0, 0, 0, 10), Ui.Auto));
        railGrid.Width = 72;
        var content = Ui.Columns((railGrid, Ui.Px(72)), (_host, Ui.Star));

        _banner.HorizontalAlignment = HorizontalAlignment.Center;
        _banner.VerticalAlignment = VerticalAlignment.Bottom;
        _banner.Margin = new Thickness(0, 0, 0, 24);
        _banner.Padding = new Thickness(16, 10, 16, 10);
        _banner.CornerRadius = new CornerRadius(8);
        _banner.BorderThickness = new Thickness(1);
        _banner.MaxWidth = 560;
        _banner.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorTertiaryBrush");
        _banner.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        _banner.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.22 };

        var root = new Grid();
        root.Children.Add(content);
        root.Children.Add(_banner);
        Content = root;

        _bannerTimer.Tick += (_, _) => { _bannerTimer.Stop(); _banner.Visibility = Visibility.Collapsed; };
        _model.BannerShown += ShowBanner;
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.Module) or nameof(AppModel.Accounts)) Render();
        };
        Loaded += (_, _) => Native.ApplyWindowTheme(this);

        InputBindings.Add(new KeyBinding(new Command(() => Compose.New()), Key.N, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Command(_model.Refresh), Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new Command(OpenSettings), Key.OemComma, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Command(EmlWindow.Choose), Key.O, ModifierKeys.Control));
        for (var i = 0; i < Modules.Length; i++)
        {
            var m = Modules[i].Module;
            InputBindings.Add(new KeyBinding(new Command(() => _model.Module = m), Key.D1 + i, ModifierKeys.Control));
        }
        Render();
    }

    private void OpenSettings() => new SettingsWindow { Owner = this }.ShowDialog();

    private void Render()
    {
        _rail.Children.Clear();
        var logo = new Image { Width = 34, Height = 34, Margin = new Thickness(0, 14, 0, 14), HorizontalAlignment = HorizontalAlignment.Center };
        try { logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Inbooox.png")); } catch { }
        Ui.AutomationName(logo, "Inbooox");
        _rail.Children.Add(logo);
        foreach (var (module, glyph, title) in Modules)
        {
            var selected = _model.Module == module;
            var label = Ui.Text(title, 11, selected ? FontWeights.SemiBold : FontWeights.Normal);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var icon = Ui.Glyph(glyph, 18);
            if (selected) { icon.SetResourceReference(TextBlock.ForegroundProperty, "InbooxAccentBrush"); label.SetResourceReference(TextBlock.ForegroundProperty, "InbooxAccentBrush"); }
            var pill = new Border { Width = 58, Height = 54, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 2, 0, 2),
                                    Child = Ui.Column(3, icon, label).WithMargin(0, 8, 0, 0), Cursor = Cursors.Hand, ToolTip = title,
                                    Background = Brushes.Transparent };
            if (selected) pill.SetResourceReference(Border.BackgroundProperty, "InbooxAccentSoftBrush");
            pill.MouseEnter += (_, _) => { if (!selected) pill.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush"); };
            pill.MouseLeave += (_, _) => { if (!selected) pill.Background = Brushes.Transparent; };
            pill.MouseLeftButtonUp += (_, _) => _model.Module = module;
            Ui.AutomationName(pill, title);
            _rail.Children.Add(pill);
        }

        if (_model.Module == Module.Mail && _model.Accounts.Count == 0) { _host.Content = Welcome(); return; }
        if (!_views.TryGetValue(_model.Module, out var view))
        {
            view = _model.Module switch
            {
                Module.Mail => new MailView(),
                Module.Calendar => new CalendarView(),
                Module.Contacts => new ContactsView(),
                _ => new ArchiveView(),
            };
            _views[_model.Module] = view;
        }
        _host.Content = view;
    }

    private FrameworkElement Welcome()
    {
        var logo = new Image { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center };
        try { logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Inbooox.png")); } catch { }
        var title = Ui.Title("Benvenuto in Inbooox", 28);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var text = Ui.Text("La tua posta, il tuo calendario e i tuoi contatti in un'unica finestra.\nCon un archivio locale per conservare e ripristinare anche la posta più vecchia.",
                           14, secondary: true, wrap: true);
        text.TextAlignment = TextAlignment.Center;
        var buttons = Ui.Row(12, Ui.Button("Aggiungi un account", () => new AccountEditor(null) { Owner = this }.ShowDialog(), primary: true),
                                 Ui.Button("Prova con l'account demo", _model.AddDemoAccount));
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        var link = Ui.Button("Ho già un archivio Inbooox…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Scegli la cartella del tuo archivio Inbooox" };
            if (dialog.ShowDialog(this) == true) { _model.SetBackupRoot(dialog.FolderName); _model.Module = Module.Archive; }
        });
        link.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = Ui.Column(18, logo, title, text, buttons, link);
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Center;
        panel.MaxWidth = 560;
        return panel;
    }

    private void ShowBanner(Banner b)
    {
        var icon = Ui.Glyph(b.IsError ? Ui.GWarning : Ui.GCheck, 16, new SolidColorBrush(b.IsError ? Color.FromRgb(0xE8, 0x8D, 0x14) : Color.FromRgb(0x2E, 0xA0, 0x4F)));
        var text = Ui.Text(b.Text, 14, wrap: true);
        text.MaxWidth = 500;
        _banner.Child = Ui.Row(10, icon, text);
        _banner.Visibility = Visibility.Visible;
        _banner.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _bannerTimer.Stop();
        _bannerTimer.Interval = TimeSpan.FromSeconds(b.IsError ? 9 : 4);
        _bannerTimer.Start();
    }
}

/// <summary>ICommand minimo per le scorciatoie da tastiera.</summary>
public sealed class Command(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
