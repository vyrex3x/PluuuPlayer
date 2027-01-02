using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;
using PluuuPlayer.Player;
using PluuuPlayer.Trackers;

namespace PluuuPlayer.Views;

public sealed class SettingsPage(JellyfinClient client) : Page(client)
{
    private static readonly string[] Languages = ["", "de", "en", "fr", "es", "it", "ja", "ko", "tr", "pl", "ru"];

    public override string Title => "Einstellungen";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Catalog.Changed += Refresh;
        App.Addons.Changed += Refresh;
        App.Updates.Changed += Refresh;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Catalog.Changed -= Refresh;
        App.Addons.Changed -= Refresh;
        App.Updates.Changed -= Refresh;
    }

    private static void Change(Func<PlayerSettings, PlayerSettings> change) => App.Settings = change(App.Settings);
    private static string LanguageTitle(string code, string none) => code.Length == 0 ? none : Formats.Language(code) ?? code;

    private ScrollViewer? _scroll;

    protected override Control Build()
    {
        var settings = App.Settings;
        var offset = _scroll?.Offset ?? default;
        var scroll = _scroll = Ui.Scroll(Form.Page(
            Form.Section(null, "Stil, Farben und Knöpfe für die App und den Player selbst gestalten und die Figur links oben anziehen.",
                Form.Link(Symbols.Palette, "Aussehen", () => Open(new DesignPage(Client))),
                Form.Link(Symbols.Sparkles, "Deine Figur", () => Open(new FigurePage(Client))),
                Form.Link(Symbols.PlayBox, "Player gestalten", () => Open(new PlayerDesignPage(Client)))),
            Form.Section("Vor dem Abspielen", "Fragt nach, welche Fassung eines Films laufen soll, zum Beispiel 4K oder 1080p.",
                Form.Picker("Quelle wählen", settings.SourceChoice, choice => choice.Title(), value => Change(known => known with { SourceChoice = value }))),
            Form.Section("Qualität und Puffer",
                "Beim Original kommt der Film unverändert an. Sonst rechnet dein Server ihn vorher kleiner, das spart Daten und hilft bei langsamem Internet. "
                + "Ein großer Puffer überbrückt Aussetzer im Netz. Er braucht bis zu 500 MB Arbeitsspeicher, der sehr große bis zu 1 GB, und der Film startet etwas später.",
                Form.Picker("Qualität beim Schauen", settings.Quality, value => value.Title(), value => Change(known => known with { Quality = value })),
                Form.Picker("Puffer", settings.Buffer, value => value.Title(), value => Change(known => known with { Buffer = value }))),
            Form.Section("Bild", "Rechnet niedrig aufgelöste Videos auf die Größe des Bildschirms hoch. Das fordert den Grafikchip. HDR und Dolby Vision bleiben immer unverändert. "
                + "„Filme und Serien, scharf“ passt für echte Aufnahmen, Anime4K für Gezeichnetes. NVIDIA RTX Video braucht eine RTX-Karte, Intel Video eine Grafik von Intel.",
                Form.Picker("Hochskalierung", settings.Upscaling, value => value.Title(), value => Change(known => known with { Upscaling = value })),
                Form.Toggle("Anime automatisch erkennen", settings.DetectsAnime, value => Change(known => known with { DetectsAnime = value }))),
            Form.Section("Ton",
                "Nur einschalten, wenn ein Receiver oder eine Soundbar an HDMI hängt. Dolby Atmos, TrueHD, DTS-HD und DTS:X kommen dort dann unverändert an. "
                + "Ausgeschaltet decodiert der PC selbst, verlustfreie Spuren bis 7.1 ohne Verlust. "
                + "Versteht dein Fernseher kein DTS, wandle es in Dolby Digital oder PCM um. „Automatisch“ reicht DTS nur beim Durchreichen weiter und nimmt sonst PCM.",
                Form.Toggle("Dolby Atmos automatisch ausgeben", settings.DetectsAtmos, value => Change(known => known with { DetectsAtmos = value })),
                Form.Toggle("Ton an Receiver durchreichen", settings.PassesAudioThrough, value => Change(known => known with { PassesAudioThrough = value })),
                Form.Picker("DTS umwandeln in", settings.Dts, value => value.Title(), value => Change(known => known with { Dts = value })),
                Form.Picker("Lautsprecher", settings.Shape.Layout, value => value.Title(), value => Change(known => known with { Shape = known.Shape with { Layout = value } })),
                Form.Toggle("Stereo auf alle Lautsprecher verteilen", settings.Shape.Upmixes, value => Change(known => known with { Shape = known.Shape with { Upmixes = value } })),
                Form.Picker("Stimmen lauter", SettingTitles.DialogSteps, settings.Shape.DialogDecibels, SettingTitles.DialogTitle, value => Change(known => known with { Shape = known.Shape with { DialogDecibels = value } })),
                Form.Toggle("Nachtmodus", settings.Shape.IsNight, value => Change(known => known with { Shape = known.Shape with { IsNight = value } })),
                Form.Picker("Sprache", Languages, settings.AudioLanguage, code => LanguageTitle(code, "Standard der Datei"), value => Change(known => known with { AudioLanguage = value }))),
            Form.Section("Untertitel und Wiedergabe", null,
                Form.Picker("Untertitel", Languages, settings.SubtitleLanguage, code => LanguageTitle(code, "Aus"), value => Change(known => known with { SubtitleLanguage = value })),
                Form.Toggle("Nächste Folge automatisch abspielen", settings.PlaysNextEpisode, value => Change(known => known with { PlaysNextEpisode = value })),
                Form.Picker("„Schaust du noch?“ fragen", SettingTitles.AskSteps, settings.AsksAfter, SettingTitles.AskTitle, value => Change(known => known with { AsksAfter = value })),
                Form.Picker("Nach einer Pause zurückspringen", SettingTitles.RewindSteps, settings.RewindsAfterPause, SettingTitles.RewindTitle, value => Change(known => known with { RewindsAfterPause = value })),
                Form.Picker("Intro und Rückblick", settings.Intro, value => value.Title(), value => Change(known => known with { Intro = value })),
                Form.Picker("Abspann und Vorschau", settings.Outro, value => value.Title(), value => Change(known => known with { Outro = value })),
                Form.Picker("Anzeige über dem Film", settings.Stats, value => value.Title(), value => Change(known => known with { Stats = value }))),
            Form.Section("Downloads",
                "Ganze Staffeln lädt die App ohne Nachfrage, bei „Jedes Mal fragen“ dann bis 1080p. Ein neuer Ordner gilt für neue Downloads.",
                Form.Picker("Qualität", settings.DownloadQuality, value => value.Title(), value => Change(known => known with { DownloadQuality = value })),
                Form.Link(Symbols.Folder, "Speicherort", ChooseFolder, note: settings.Downloads)),
            Form.Section("Jellyfin",
                "Zeigt auch Filme, Serien und Anime außerhalb deiner Jellyfin-Bibliothek an. Beim Abspielen wird automatisch eine passende Quelle gesucht. Dafür muss auf deinem Server die Erweiterung „Pluuu Entdecken“ laufen.",
                Form.Toggle("Erweiterte Suche & Entdecken", App.Catalog.IsOn, value =>
                {
                    App.Catalog.Set(value);
                    Refresh();
                }),
                App.Catalog.IsOn ? Form.Link(Symbols.Server, "Servererweiterung", () => Open(new CatalogConnectPage(Client)),
                    note: App.Catalog.IsReachable switch { true => "Verbunden", false => App.Catalog.Failure, _ => "Wird geprüft …" }, isChecked: App.Catalog.IsReachable == true) : null),
            Form.Section("Erweiterungen", "Add-ons im Format von Stremio bringen eigene Listen, Beschreibungen, Quellen und Untertitel mit. Plugins im Format von Nuvio suchen nur nach Quellen.",
                Form.Link(Symbols.Plus, "Add-ons und Plugins", () => Open(new AddonsPage(Client)), note: App.Addons.Installed.Select(addon => addon.Manifest.Name).Concat(App.Addons.Repos.Select(repo => repo.Name)).ToList() is { Count: > 0 } names ? string.Join(", ", names) : "Noch nichts eingetragen")),
            Form.Section("Liederkennung", null, Form.Link(Symbols.Music, "Welches Lied läuft?", () => Open(new SongPage(Client)))),
            Form.Section("Verbinden", "Bei Trakt, Simkl, WeTrakr, AniList und MyAnimeList anmelden (Omniphile läuft über Trakt) oder in Discord zeigen, was du gerade schaust. Steuern können dich nur Geräte, die am selben Server mit deinem Benutzer angemeldet sind.",
                Form.Toggle("Andere Geräte dürfen diese App steuern", settings.AllowsControl, value => Change(known => known with { AllowsControl = value })),
                Form.Link(Symbols.Clipboard, "Tracker", () => Open(new TrackersPage(Client))),
                Form.Link(Symbols.Plus, "Seerr, Radarr und Sonarr", () => Open(new WishConnectPage(Client)), note: "Filme und Serien wünschen", isChecked: App.Wishes.IsConnected),
                Form.Link(Symbols.Chat, "Discord", () => Open(new DiscordPage(Client)))),
            Form.Section("Konto", null,
                Form.Value("Server", App.ServerName), Form.Value("Benutzer", Client.Credentials?.UserName),
                Form.Link(Symbols.People, "Konto wechseln oder hinzufügen", App.ChangeAccount, note: "Dieses bleibt gemerkt"),
                Form.Link(Symbols.Logout, "Abmelden", () => MainWindow.Of(this)?.Ask("Von diesem Server abmelden?", "Geladene Filme bleiben auf dem PC.", "Abmelden", App.SignOut), isDestructive: true)),
            Form.Section(null, $"Pluuu Player {AppInfo.Version} für Windows",
                App.Updates.Progress is { } percent ? Form.Message(Symbols.Download, $"Neue Version wird geladen … {percent} %")
                    : App.Updates.Version is { } version ? Form.Link(Symbols.Download, $"Auf Version {version} aktualisieren", () => _ = App.Updates.Install(), note: App.Updates.Message ?? "Die App startet danach neu")
                    : Form.Link(Symbols.Download, "Nach neuer Version suchen", () => _ = App.Updates.Look(isAsked: true), note: App.Updates.Message),
                Form.Link(Symbols.Keyboard, "Tastenkürzel", () => Open(new KeysPage(Client))),
                Form.Link(Symbols.Info, "Open-Source-Lizenzen", () => Open(new LicensesPage(Client))))));
        // Ein Schalter baut die Seite neu, sie soll dabei nicht nach oben springen.
        scroll.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => scroll.Offset = offset, Avalonia.Threading.DispatcherPriority.Loaded);
        return scroll;
    }

    private async void ChooseFolder()
    {
        if (TopLevel.GetTopLevel(this) is not { } window) return;
        var chosen = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Ordner für Downloads" });
        if (chosen.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        Change(known => known with { DownloadFolder = path });
        Refresh();
    }
}

public sealed class KeysPage(JellyfinClient client) : Page(client)
{
    public override string Title => "Tastenkürzel";

    protected override Control Build() => Ui.Scroll(Form.Page(
        Form.Section("Im Player", null, new[]
        {
            ("Leertaste oder K", "Pause und weiter"), ("← und →", "Zurück und vor"), ("Umschalt + ← und →", "Eine Minute springen"), ("↑ und ↓", "Lautstärke, beim Fernsehen voriger und nächster Sender"), ("R", "Sender aufnehmen"), ("M", "Stumm"),
            ("F oder Doppelklick", "Vollbild"), ("Esc", "Vollbild verlassen, dann schließen"), ("A", "Nächste Tonspur"), ("U", "Nächste Untertitel"), ("L", "Welches Lied läuft?"),
            ("N", "Nächste Folge"), ("Eingabe oder S", "Intro oder Abspann überspringen"), ("D", "Anzeige mit Format und Datenrate"), ("T", "Einschlaf-Timer"), ("Bild ↑ und Bild ↓", "Voriges und nächstes Kapitel"), ("E, C, I und Q", "Folgen, Kapitel, Info und Quelle, beim Fernsehen Sender (E) und Programm (I)"), ("P", "Kleines Fenster im Vordergrund"), ("0 bis 9", "Zu 0 bis 90 % springen"), ("+ und −", "Schneller und langsamer"),
        }.Select(entry => Form.Value(entry.Item1, entry.Item2))),
        Form.Section("In der Mediathek", null, new[]
        {
            ("Strg + F", "Suche"), ("Strg + 1 bis 9", "Bereich öffnen"), ("Esc oder Alt + ←", "Zurück"), ("F5", "Neu laden"), ("F11", "Vollbild"),
            ("Umschalt + Mausrad", "Reihe seitlich verschieben"),
        }.Select(entry => Form.Value(entry.Item1, entry.Item2)))));
}

/// <summary>Hinweise zu den eingebundenen Bibliotheken. Die vollständigen Texte liegen im Ordner „Lizenzen" neben der App.</summary>
public sealed class LicensesPage(JellyfinClient client) : Page(client)
{
    private static readonly (string Name, string License, string Source)[] Components =
    [
        ("mpv / libmpv", "LGPL-2.1 oder neuer, ohne GPL-Teile gebaut", "github.com/mpv-player/mpv"),
        ("FFmpeg", "LGPL-3.0 oder neuer, Teil von libmpv", "ffmpeg.org"),
        ("libplacebo", "LGPL-2.1 oder neuer, Teil von libmpv", "code.videolan.org/videolan/libplacebo"),
        ("libass", "ISC, Teil von libmpv", "github.com/libass/libass"),
        ("dav1d", "BSD-2-Clause, Teil von libmpv", "code.videolan.org/videolan/dav1d"),
        ("Avalonia", "MIT, © AvaloniaUI OÜ", "github.com/AvaloniaUI/Avalonia"),
        ("SkiaSharp und Skia", "MIT und BSD-3-Clause", "github.com/mono/SkiaSharp"),
        ("HarfBuzz", "MIT", "github.com/harfbuzz/harfbuzz"),
        ("ANGLE", "BSD-3-Clause", "chromium.googlesource.com/angle/angle"),
        ("Velopack", "MIT", "github.com/velopack/velopack"),
        (".NET", "MIT, © .NET Foundation", "github.com/dotnet/runtime"),
        ("Material Design Icons", "Apache-2.0, © Pictogrammers", "pictogrammers.com"),
        ("Jint und Acornima", "BSD-2-Clause und BSD-3-Clause", "github.com/sebastienros/jint"),
        ("cheerio und crypto-js", "MIT, mit Teilen unter BSD-2-Clause", "github.com/cheeriojs/cheerio"),
        ("Nunito", "SIL Open Font License 1.1", "github.com/googlefonts/nunito"),
        ("Anime4K", "MIT, © 2019–2021 bloc97", "github.com/bloc97/Anime4K"),
    ];

    public override string Title => "Lizenzen";

    protected override Control Build() => Ui.Scroll(Form.Page(Form.Section(null,
        "libmpv-2.dll liegt als eigene Datei neben der App und darf durch eine andere Fassung ersetzt werden. Den Quelltext nennt der Ordner „Lizenzen“.",
        Components.Select(component => (Control)Ui.Column(3,
            Ui.Text(component.Name, 15, FontWeight.Bold), Ui.Text(component.License, 13), Ui.Text(component.Source, 12.5, opacity: 0.7)).Margin(0, 6, 0, 6)))));
}

/// <summary>Hier gestaltet man die App selbst: Farben, Knöpfe und Hintergrund. Alles wirkt sofort.</summary>
public sealed class DesignPage(JellyfinClient client) : Page(client)
{
    private Vector _offset;

    public override string Title => "Aussehen";

    private static AppTheme Now => App.Theme;

    protected override Control Build()
    {
        var theme = Now;
        Control Part(string title, Func<ThemeColors, Rgb> read, Func<ThemeColors, Rgb, ThemeColors> write) =>
            Form.Color(title, read(theme.Colors), value => App.Theme = Now with { Colors = write(Now.Colors, value) });

        List<Control?> motion = [Form.Picker("Bewegung", theme.Motion, value => value.Title(), value => App.Theme = Now with { Motion = value })];
        if (theme.Motion != Motion.Off)
        {
            motion.Add(Form.Picker("Tempo", theme.MotionSpeed, value => value.SpeedTitle(), value => App.Theme = Now with { MotionSpeed = value }));
            motion.Add(Form.Picker("Menge", theme.MotionAmount, value => value.AmountTitle(), value => App.Theme = Now with { MotionAmount = value }));
        }

        var scroll = Ui.Scroll(Form.Page(
            Preview(),
            Form.Section("Stil", "Ein neuer Stil bringt passende Farben und Knöpfe mit. Danach kannst du alles einzeln ändern.", new StylePicker(theme.Style, false, style =>
            {
                if (style is not { } chosen) return;
                App.Theme = Now.SwitchedTo(chosen);
                // Folgt der Player der App, bekommt er auch ihre Zeitleiste.
                if (App.PlayerLook.Style is null) App.PlayerLook = App.PlayerLook.WithStyle(null, chosen);
            })),
            Form.Section("Farbthema", null, new ScrollRow(AppTheme.Presets.Select(preset => new PresetButton(preset, preset.Colors == theme.Colors, () => App.Theme = Now with { Colors = preset.Colors })), 14, 4)),
            Form.Section("Eigene Farben", null,
                Part("Hintergrund", colors => colors.Background, (colors, value) => colors with { Background = value }),
                Part("Kästen", colors => colors.Surface, (colors, value) => colors with { Surface = value }),
                Part("Knöpfe", colors => colors.Accent, (colors, value) => colors with { Accent = value }),
                Part("Aufkleber", colors => colors.Highlight, (colors, value) => colors with { Highlight = value })),
            Form.Section("Knöpfe", null,
                Form.Picker("Form", theme.ButtonShape, value => value.Title(), value => App.Theme = Now with { ButtonShape = value }),
                Form.Picker("Stil", theme.ButtonLook, value => value.Title(), value => App.Theme = Now with { ButtonLook = value })),
            Form.Section("Animationen", "Wie Seiten, Kacheln und Knöpfe auftreten und auf die Maus reagieren.",
                Form.Picker("Animationen in der App", theme.Liveliness, value => value.Title(), value => App.Theme = Now with { Liveliness = value })),
            Form.Section("Animierter Hintergrund", "Im Stromsparmodus, bei ausgeschalteten Animationseffekten und in einem Fenster im Hintergrund steht er still.", motion),
            Form.Section("Zeichenstil", null,
                Form.Picker("Muster", theme.Pattern, value => value.Title(), value => App.Theme = Now with { Pattern = value }),
                Form.Toggle("Dicke Konturen", theme.HasThickOutlines, value => App.Theme = Now with { HasThickOutlines = value })),
            Form.Section(null, null, Form.Link(Symbols.Retry, "Alles zurücksetzen", () => App.Theme = AppTheme.Standard(Now.Style), isDestructive: true))));
        // Jede Änderung baut die Seite neu. Die Stelle bleibt dabei dieselbe.
        var offset = _offset;
        scroll.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            scroll.Offset = offset;
            scroll.ScrollChanged += (_, _) => _offset = scroll.Offset;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        return scroll;
    }

    private static Control Preview() => Ui.Column(16,
        Ui.Columns("*,Auto", 0, new SectionTitle("So sieht es aus").Align(vertical: VerticalAlignment.Center), new Mascot().Sized(80, 80)),
        Ui.Flow(12, new ThemedButton("Abspielen", true, symbol: Symbols.Play), new ThemedButton("Von vorn")),
        Ui.Flow(8, new Sticker("2025"), new Sticker("4K"), new Sticker("Dolby Vision")),
        new ThemedPanel(Ui.Text("Texte stehen in Kästen wie diesem.")));
}

internal sealed class PresetButton(Preset preset, bool isSelected, Action choose) : View
{
    protected override Control Build()
    {
        var dots = Ui.Row(-8, new[] { preset.Colors.Surface, preset.Colors.Accent, preset.Colors.Highlight }.Select(color => new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = color.Brush, BorderBrush = Brushes.Black, BorderThickness = new Thickness(2),
        })).Center();
        return new SquishButton(Ui.Column(8,
            new ThemedFrame(new Border { Background = preset.Colors.Background.Brush, Child = dots, Width = 98, Height = 62 }, 12),
            Ui.Label(isSelected ? Symbols.CheckCircle : Symbols.Circle, preset.Name, 12.5).Align(HorizontalAlignment.Center)), choose).Named(preset.Name, showsTip: false);
    }
}

/// <summary>Auswahl der Stile als Kacheln, jede in ihrem eigenen Aussehen.</summary>
internal sealed class StylePicker(AppStyle? selection, bool includesAppStyle, Action<AppStyle?> choose) : View
{
    protected override Control Build()
    {
        Control Tile(AppStyle? style, string title, AppTheme theme)
        {
            var box = new Border
            {
                Width = 112, Height = 92, Background = theme.Colors.Surface.Brush, Padding = new Thickness(6),
                Child = Ui.Column(3, new ThemedFigure().Sized(height: 54), Ui.Text(title, 13, FontWeight.ExtraBold, lines: 1).Align(HorizontalAlignment.Center)),
            };
            return new SquishButton(Ui.Column(10,
                new ThemedFrame(box, 12).Themed(theme, theme.Colors.Surface.Text),
                Ui.Icon(style == selection ? Symbols.CheckCircle : Symbols.Circle, 20).Align(HorizontalAlignment.Center)), () => choose(style)).Named(title, showsTip: false);
        }
        IEnumerable<Control> tiles = StyleSpec.InOrder.Select(style => Tile(style, StyleSpec.For(style).Title, AppTheme.Standard(style)));
        return new ScrollRow(includesAppStyle ? tiles.Prepend(Tile(null, "Wie die App", App())) : tiles, 18, 8, 20);
        static AppTheme App() => AppModel.Shared.Theme;
    }
}

/// <summary>Gestaltet den Player: Stil, Farben, Knöpfe, Leiste und Untertitel, mit Vorschau.</summary>
public sealed class PlayerDesignPage(JellyfinClient client) : Page(client)
{
    private readonly Decorator _preview = new();

    public override string Title => "Player gestalten";

    private static PlayerLook Now { get => App.PlayerLook; set => App.PlayerLook = value; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.DesignChanged += ShowPreview;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.DesignChanged -= ShowPreview;
    }

    private void ShowPreview() => _preview.Child = new PlayerPreview(Now, Now.ThemeFor(App.Theme));

    /// <summary>Nach Änderungen, die andere Zeilen ein- oder ausblenden.</summary>
    private void Change(PlayerLook look)
    {
        Now = look;
        Refresh();
    }

    protected override Control Build()
    {
        var look = Now;
        (_preview.Parent as Panel)?.Children.Remove(_preview);
        ShowPreview();
        List<Control?> colors = [Form.Toggle("Eigene Farben", look.UsesOwnColors, value => Change(Now with { UsesOwnColors = value }))];
        if (look.UsesOwnColors)
        {
            colors.Add(Form.Color("Play-Knopf und Leiste", look.Accent, value => Now = Now with { Accent = value }));
            colors.Add(Form.Color("Symbole und Schrift", look.Controls, value => Now = Now with { Controls = value }));
        }
        colors.Add(Form.Slider("Abdunkeln", look.Dimming, 0, 0.8, value => Now = Now with { Dimming = value }));

        // Die Vorschau bleibt beim Scrollen oben stehen.
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var sections = Ui.Scroll(Form.Page(
            Form.Section("Stil", null, new StylePicker(look.Style, true, style => Change(Now.WithStyle(style, App.Theme.Style)))),
            Form.Section("Bedienung", null,
                Form.Picker("Knopfgröße", look.ButtonSize, value => value.Title(), value => Now = Now with { ButtonSize = value }),
                Form.Picker("Zeitleiste", look.Bar, value => value.Title(), value => Now = Now with { Bar = value }),
                Form.Picker("Sprungweite", PlayerLook.SkipChoices, look.SkipSeconds, value => $"{value} Sekunden", value => Now = Now with { SkipSeconds = value }),
                Form.Toggle("Bild- und Tonformat anzeigen", look.ShowsFormats, value => Now = Now with { ShowsFormats = value })),
            Form.Section("Farben", null, colors),
            Form.Section("Untertitel", null,
                Form.Slider("Größe", look.SubtitleSize, 0.6, 1.8, value => Now = Now with { SubtitleSize = value }),
                Form.Color("Farbe", look.SubtitleColor, value => Now = Now with { SubtitleColor = value }),
                Form.Toggle("Dunkler Kasten", look.HasSubtitleBox, value => Now = Now with { HasSubtitleBox = value })),
            Form.Section(null, null, Form.Link(Symbols.Retry, "Alles zurücksetzen", () => Change(new PlayerLook()), isDestructive: true))));
        Grid.SetRow(sections, 1);
        var preview = Ui.Layers(_preview).Margin(28, 4, 28, 16).Within(816);
        layout.Children.Add(preview);
        layout.Children.Add(sections);
        return layout;
    }
}

/// <summary>Verkleinerter Player mit denselben Bausteinen wie der echte.</summary>
internal sealed class PlayerPreview : Decorator
{
    public PlayerPreview(PlayerLook look, AppTheme theme)
    {
        var subtitle = new Border
        {
            Background = look.HasSubtitleBox ? Colors.Black.Brush(0.65) : null, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 3),
            Child = new TextBlock
            {
                Text = "So sehen Untertitel aus.", FontSize = 18 * look.SubtitleSize, FontWeight = FontWeight.Bold, FontFamily = new FontFamily("Segoe UI"), Foreground = look.SubtitleColor.Brush,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 5, OffsetX = 0, OffsetY = 1 },
            },
        }.Align(HorizontalAlignment.Center);
        var bottom = Ui.Column(8, subtitle, Ui.Columns("Auto,*,Auto", 12,
            Ui.Text("42:16", 13, FontWeight.Bold), new SeekTrack(look.Bar) { Fraction = 0.36, Height = 30 }, Ui.Text("-1:14:44", 13, FontWeight.Bold))).Align(vertical: VerticalAlignment.Bottom);
        var top = Ui.Column(8, Ui.Text("Nordlicht", 18, FontWeight.ExtraBold), look.ShowsFormats ? Ui.Flow(8, new Sticker("Dolby Vision"), new Sticker("Dolby Atmos")) : null).Align(vertical: VerticalAlignment.Top);
        var buttons = new LayoutTransformControl { Child = new TransportButtons(look, isPlaying: true), LayoutTransform = new ScaleTransform(0.72, 0.72) }.Center().Margin(0, 0, 0, 20);
        Child = new Border
        {
            Height = 250, CornerRadius = new CornerRadius(18), ClipToBounds = true, IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Colors.Teal, 0), new GradientStop(Colors.Indigo, 0.5), new GradientStop(Colors.Black, 1) },
            },
            Child = Ui.Layers(new Border { Background = Colors.Black.Brush(look.Dimming) }, Ui.Layers(top, bottom).Margin(16, 14, 16, 12), buttons),
        }.Themed(theme, look.ControlColor);
    }
}

/// <summary>Zeigt Freunden in Discord, was gerade läuft.</summary>
public sealed class DiscordPage(JellyfinClient client) : Page(client)
{
    public override string Title => "Discord";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Presence.Changed += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Presence.Changed -= Refresh;
    }

    protected override Control Build() => Ui.Scroll(Form.Page(Form.Section(null,
        "Deine Freunde sehen dann unter deinem Namen, was du schaust, mit Folge und Zeitleiste. Discord muss auf diesem PC offen sein. "
        + "Das Poster kommt von einer öffentlichen Filmdatenbank. Deine Serveradresse und dein Benutzername bleiben geheim.",
        PresenceCenter.IsAvailable
            ? [Form.Picker("In Discord zeigen", App.Settings.Discord, value => value.Title(), value => App.Settings = App.Settings with { Discord = value }),
                Form.Value("Verbindung", App.Presence.Status)]
            : [Ui.Text("Discord ist in dieser Version noch nicht freigeschaltet.")])));
}

/// <summary>Was die Liederkennung tut und der eigene Schlüssel dafür.</summary>
public sealed class SongPage(JellyfinClient client) : Page(client)
{
    public override string Title => "Liederkennung";

    protected override Control Build()
    {
        var key = new TextBox { Text = App.Songs.Key, PasswordChar = '•', MinWidth = 300, PlaceholderText = "Leer: zehn Lieder am Tag" }.Named("Schlüssel von AudD", showsTip: false);
        key.TextChanged += (_, _) => { if ((key.Text ?? "").Trim() != App.Songs.Key) App.Songs.Key = key.Text ?? ""; };
        return Ui.Scroll(Form.Page(
            Form.Section("So geht es", "Die Taste L tut dasselbe.",
                Form.Message(Symbols.Music, "Drück im Player auf die Note, während Musik läuft. Die App zeigt dann Titel, Künstler und Album."),
                Form.Message(Symbols.Info, "Dafür gehen die letzten zehn Sekunden Ton an den Dienst AudD, sonst nichts. Ohne Knopfdruck verlässt kein Ton deinen PC."),
                Form.Message(Symbols.Warning, "Shazam selbst lässt andere Apps unter Windows nicht zu. AudD erkennt Lieder auf dieselbe Weise.")),
            Form.Section("Eigener Schlüssel", "Ohne Schlüssel sind zehn Erkennungen am Tag frei. Mit einem Konto bei AudD gibt es 300 zum Testen innerhalb von 14 Tagen, danach kostet der Dienst Geld. Der Schlüssel bleibt verschlüsselt auf diesem PC.",
                Form.Row("Schlüssel", key),
                Form.Link(Symbols.OpenOutside, "Schlüssel bei AudD holen", () => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri("https://dashboard.audd.io/"))))));
    }
}

public sealed class TrackersPage(JellyfinClient client) : Page(client)
{
    public override string Title => "Tracker";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Trackers.Changed += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Trackers.Changed -= Refresh;
    }

    protected override Control Build() => Ui.Scroll(Form.Page(Form.Section(null,
        "Was du hier schaust, landet automatisch in deinem Verlauf. Als gesehen zählt es ab 80 %.",
        TrackerServices.All.Select(service => Form.Link(null, service.ToString(), () => Open(new TrackerPage(Client, service)),
            note: App.Trackers.Messages.GetValueOrDefault(service) ?? (!TrackerCenter.IsAvailable(service) ? "Noch nicht freigeschaltet"
                : service.TracksOnlyAnime() ? "Nur Anime" : "Filme, Serien und Anime"),
            isChecked: App.Trackers.IsConnected(service)))
            .Append(Form.Link(null, "Omniphile", () => Open(new OmniphilePage(Client)), note: "Über Trakt", isChecked: App.Trackers.IsConnected(TrackerService.Trakt))))));
}

/// <summary>Omniphile nimmt nichts direkt von anderen Apps an. Der Weg dorthin führt über Trakt, das sich mit Omniphile in beide Richtungen abgleicht.</summary>
public sealed class OmniphilePage(JellyfinClient client) : Page(client)
{
    public override string Title => "Omniphile";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Trackers.Changed += Refresh;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Trackers.Changed -= Refresh;
    }

    protected override Control Build()
    {
        var isConnected = App.Trackers.IsConnected(TrackerService.Trakt);
        return Ui.Scroll(Form.Page(
            Form.Section(null, "Ein kostenloses Trakt-Konto lässt seit Juli 2026 wohl nur eine verbundene App zu. Für Pluuu Player und Omniphile zugleich brauchst du dann Trakt VIP.",
                Ui.Text("Omniphile hat keine eigene Schnittstelle für andere Apps, gleicht sich aber kostenlos mit Trakt ab. So kommt alles, was du hier schaust, auch dort an."),
                isConnected ? Form.Message(Symbols.CheckCircle, "1. Trakt ist hier angemeldet") : new ThemedButton("1. Bei Trakt anmelden", true, () => Open(new TrackerPage(Client, TrackerService.Trakt)), Symbols.PersonCheck).Align(HorizontalAlignment.Left).Margin(0, 6, 0, 8),
                Ui.Text("2. Verbinde dann in der App Omniphile in den Einstellungen dasselbe Trakt-Konto."),
                Ui.Text("Deine Liste „For Later“ aus Omniphile ist die Merkliste von Trakt. Du findest sie hier unter „Erkunden“."),
                Form.Link(Symbols.OpenOutside, "Omniphile im Browser ansehen", async () => { if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher) await launcher.LaunchUriAsync(new Uri("https://www.omniphile.app/")); }))));
    }
}

/// <summary>Anmelden bei einem Dienst: Die Seite des Dienstes öffnet sich im Browser, die App wartet auf die Bestätigung.</summary>
public sealed class TrackerPage(JellyfinClient client, TrackerService service) : Page(client)
{
    private DeviceCode? _code;
    private CancellationTokenSource? _connection;
    private string? _failure;

    public override string Title => service.ToString();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Trackers.Changed += Refresh;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Trackers.Changed -= Refresh;
        _connection?.Cancel();
    }

    protected override Control Build()
    {
        IEnumerable<Control?> rows;
        if (App.Trackers.IsConnected(service))
        {
            rows =
            [
                Form.Message(Symbols.CheckCircle, "Angemeldet"),
                Form.Toggle("Automatisch eintragen", App.Trackers.For(service).IsEnabled, value => App.Trackers.SetEnabled(service, value)),
                TrackerClient.KeepsPosition(service) ? Form.Toggle($"Weiterschauen, wo {service} aufgehört hat", App.Trackers.For(service).Resumes, value => App.Trackers.SetResumes(service, value)) : null,
                App.Trackers.Messages.GetValueOrDefault(service) is { } message ? Ui.Text(message) : null,
                Form.Link(Symbols.Logout, "Abmelden", () => App.Trackers.Disconnect(service), isDestructive: true),
            ];
        }
        else if (!TrackerCenter.IsAvailable(service)) rows = [Ui.Text($"{service} ist in dieser Version noch nicht freigeschaltet.")];
        else if (_connection is not null) rows = [Waiting()];
        else rows = [new ThemedButton($"Bei {service} anmelden", true, SignIn, Symbols.PersonCheck).Align(HorizontalAlignment.Center).Margin(0, 10, 0, 12)];
        return Ui.Scroll(Form.Page(
            Form.Section(null, service.TracksOnlyAnime() ? "Gesehene Folgen von Anime werden automatisch in deiner Liste eingetragen."
                : "Filme und Folgen werden beim Schauen automatisch eingetragen. Mit „Weiterschauen“ stehen angefangene Titel auch dann auf der Startseite, wenn du sie "
                    + "woanders geschaut hast, und starten an der Stelle, die sich der Dienst gemerkt hat.", rows),
            _failure is null ? null : Form.Section(null, null, Form.Message(Symbols.Warning, _failure)),
            service == TrackerService.AniList && !App.Trackers.IsConnected(service) && AppInfo.ClientId("AniListPage") is { } page ? OtherWay(page) : null));
    }

    /// <summary>Diese Anmeldung endet nicht in der App, sondern mit einem Text zum Kopieren. Sie geht auch, wenn der Rücksprung in die App nicht klappt.</summary>
    private Control OtherWay(string page)
    {
        var text = new TextBox { PlaceholderText = "2. Text einsetzen", MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center, PasswordChar = '•' }.Named("Text einsetzen", showsTip: false);
        return Form.Section("Klappt das nicht?", $"Öffne {service}, erlaube „Pluuu Player TV“, kopiere den langen Text und setz ihn hier ein.", Ui.Column(12,
            new ThemedButton($"1. {service} öffnen", false, () => Launch(new Uri($"https://anilist.co/api/v2/oauth/authorize?client_id={page}&response_type=token")), Symbols.OpenOutside).Align(HorizontalAlignment.Left),
            text, new ThemedButton("3. Mit Text anmelden", true, () => SignIn(text.Text ?? "")).Align(HorizontalAlignment.Left)).Margin(0, 8, 0, 12));
    }

    private async void SignIn(string pasted)
    {
        _failure = TrackerClient.TokenIn(pasted) is null ? $"Das ist nicht der ganze Text. Kopiere alles, was {service} anzeigt." : null;
        if (TrackerClient.TokenIn(pasted) is { } found)
        {
            var token = new TrackerToken(found);
            try
            {
                if (await App.Trackers.Client(service).Accepts(token))
                {
                    _connection?.Cancel();
                    App.Trackers.Connect(service, token);
                }
                else _failure = $"{service} nimmt diesen Text nicht an. Kopiere ihn noch einmal ganz.";
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { _failure = "Keine Verbindung zum Dienst."; }
        }
        Refresh();
    }

    private Control Waiting()
    {
        Control? code = _code is null ? null : Ui.Row(16, new SelectableTextBlock
        {
            Text = _code.UserCode, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 34, FontWeight = FontWeight.Black, VerticalAlignment = VerticalAlignment.Center,
        }, CopyButton(_code.UserCode)).Align(HorizontalAlignment.Center);
        return Ui.Column(14,
            _code is null ? Ui.Text("Bestätige die Anmeldung im Browser. Danach öffnet sich Pluuu Player von selbst wieder.").Align(HorizontalAlignment.Center)
                : Ui.Text("Falls die Seite nach einem Code fragt (er ist schon kopiert):").Align(HorizontalAlignment.Center),
            code,
            Ui.Row(12, new BusyRing(24), Ui.Text("Warte auf deine Anmeldung …")).Align(HorizontalAlignment.Center),
            Ui.Row(12, _code is { } known ? new ThemedButton("Anmeldeseite öffnen", true, () => Launch(known.VerificationUrl), Symbols.OpenOutside) : null,
                new ThemedButton("Abbrechen", false, () => _connection?.Cancel())).Align(HorizontalAlignment.Center)).Margin(0, 14, 0, 16);
    }

    /// <summary>Kopiert den Code noch einmal, falls inzwischen etwas anderes in der Zwischenablage liegt.</summary>
    private ThemedButton CopyButton(string code)
    {
        var button = new ThemedButton("Code kopieren", symbol: Symbols.Copy).Named("Code kopieren", showsTip: false).Align(vertical: VerticalAlignment.Center);
        button.Click += async (_, _) =>
        {
            if (!await Copy(code)) return;
            button.Content = Ui.Label(Symbols.Check, "Kopiert", 15, FontWeight.ExtraBold);
            await Task.Delay(2000);
            button.Content = Ui.Label(Symbols.Copy, "Code kopieren", 15, FontWeight.ExtraBold);
        };
        return button;
    }

    /// <returns>false, wenn gerade ein anderes Programm die Zwischenablage festhält.</returns>
    private async Task<bool> Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or TimeoutException or InvalidOperationException) { return false; }
        return true;
    }

    private void Launch(Uri url) => TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(url);

    private async void SignIn()
    {
        if (_connection is not null) return;
        _failure = null;
        var connection = _connection = new CancellationTokenSource();
        Refresh();
        try { App.Trackers.Connect(service, await Token(App.Trackers.Client(service), connection.Token)); }
        catch (OperationCanceledException) when (connection.IsCancellationRequested) { }
        catch (Exception error) { _failure = error is TrackerException ? error.Message : "Keine Verbindung zum Dienst."; }
        (_code, _connection) = (null, null);
        Refresh();
    }

    private async Task<TrackerToken> Token(TrackerClient tracker, CancellationToken cancel)
    {
        if (service.UsesDeviceCode())
        {
            _code = await tracker.RequestDeviceCode(cancel);
            Refresh();
            // Simkl füllt den Code selbst ein. Bei den anderen reicht Einfügen.
            await Copy(_code.UserCode);
            Launch(_code.VerificationUrl);
            return await tracker.WaitForApproval(_code, cancel);
        }
        string verifier = TrackerClient.MakeVerifier(), state = Guid.NewGuid().ToString();
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Opened(string link)
        {
            if (link.StartsWith($"{TrackerServices.CallbackScheme}://{service.ToString().ToLowerInvariant()}", StringComparison.OrdinalIgnoreCase)) answer.TrySetResult(link);
        }
        Links.Opened += Opened;
        try
        {
            Launch(tracker.AuthorizationUrl(verifier, state));
            return await tracker.TokenFromCallback(await answer.Task.WaitAsync(TimeSpan.FromMinutes(10), cancel), verifier, state, cancel);
        }
        catch (TimeoutException) { throw new TrackerException(TrackerFailure.Expired); }
        finally { Links.Opened -= Opened; }
    }
}
