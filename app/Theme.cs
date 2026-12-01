using System.Windows;
using System.Windows.Media;

namespace ItsCopy;

// Temaer oven på WPF's Windows 11-tema (Fluent). "Pink" er det lyse tema med pink farver i stedet for Windows' accentfarve.
static class Themes
{
    public static (string Key, string Name)[] All =>
    [
        ("System", Lang.T("theme.system")),
        ("Light", Lang.T("theme.light")),
        ("Dark", Lang.T("theme.dark")),
        ("Pink", Lang.T("theme.pink")),
    ];

    static readonly List<object> _applied = [];
    static Brush? _windowBackground;
    static bool _hooked;

    public static string? Current { get; private set; }
    public static event Action? Changed;

    public static void Apply(string? theme)
    {
        Current = theme;
        var app = Application.Current;
        foreach (var k in _applied) app.Resources.Remove(k);
        _applied.Clear();
        _windowBackground = null;

#pragma warning disable WPF0001
        app.ThemeMode = theme switch
        {
            "Light" or "Pink" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
#pragma warning restore WPF0001

        if (theme == "Pink") ApplyPink(app);

        // Vinduer der allerede er åbne, og vinduer der åbnes senere
        foreach (Window w in app.Windows) SetBackground(w);
        if (!_hooked)
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => SetBackground((Window)s)));
            _hooked = true;
        }
        Changed?.Invoke();
    }

    static void SetBackground(Window w)
    {
        if (_windowBackground is not null) w.Background = _windowBackground;
        else w.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
    }

    static void ApplyPink(Application app)
    {
        var accent = Color.FromRgb(0xD6, 0x33, 0x84);       // pink
        var accentHover = Color.FromRgb(0xE0, 0x55, 0x9A);
        var accentPressed = Color.FromRgb(0xB8, 0x2A, 0x70);
        var accentText = Color.FromRgb(0xC2, 0x18, 0x6E);
        var background = Color.FromRgb(0xFF, 0xEF, 0xF6);   // lys rosa
        var card = Color.FromRgb(0xFF, 0xFA, 0xFC);
        var stroke = Color.FromRgb(0xF4, 0xC2, 0xDA);
        var selected = Color.FromRgb(0xFB, 0xD0, 0xE4);
        var hover = Color.FromRgb(0xFD, 0xE4, 0xEF);

        void Set(string key, object value)
        {
            app.Resources[key] = value;
            _applied.Add(key);
        }
        void Brush(Color c, params string[] keys)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            foreach (var k in keys) Set(k, b);
        }

        foreach (var k in new[] { "SystemAccentColor", "SystemAccentColorPrimary", "SystemAccentColorSecondary", "SystemAccentColorTertiary",
                                   "SystemAccentColorLight", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
                                   "SystemAccentColorDark", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3" })
            Set(k, accent);

        Brush(accent, "AccentFillColorDefaultBrush", "AccentButtonBackground", "CheckBoxCheckBackgroundFillChecked",
              "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundFillIndeterminate", "CheckBoxCheckBackgroundStrokeIndeterminate",
              "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "AccentFillColorSelectedTextBackgroundBrush",
              "ProgressBarForeground", "ProgressBarIndicatorForeground", "TextControlBorderBrushFocused", "TextControlFocusedBorderBrush",
              "ListBoxItemSelectedBackgroundThemeBrush");
        Brush(accentHover, "AccentFillColorSecondaryBrush", "AccentButtonBackgroundPointerOver", "CheckBoxCheckBackgroundFillCheckedPointerOver",
              "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundFillIndeterminatePointerOver",
              "RadioButtonOuterEllipseCheckedStrokePointerOver");
        Brush(accentPressed, "AccentFillColorTertiaryBrush", "AccentButtonBackgroundPressed", "CheckBoxCheckBackgroundFillCheckedPressed",
              "CheckBoxCheckBackgroundStrokeCheckedPressed", "CheckBoxCheckBackgroundFillIndeterminatePressed");
        Brush(accentText, "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
              "HyperlinkForeground", "HyperlinkButtonForeground");
        Brush(Colors.White, "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush", "AccentButtonForeground",
              "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed", "TextOnAccentFillColorSelectedTextBrush");
        Brush(background, "ApplicationBackgroundBrush", "SolidBackgroundFillColorBaseBrush");
        Brush(card, "CardBackgroundFillColorDefaultBrush", "SolidBackgroundFillColorSecondaryBrush");
        Brush(stroke, "CardStrokeColorDefaultBrush");
        Brush(selected, "TreeViewItemBackgroundSelected", "ListBoxItemBackgroundSelectedPressedThemeBrush");
        Brush(hover, "TreeViewItemBackgroundPointerOver", "ListBoxItemUnselectedBackgroundPointerOverThemeBrush");

        var bg = new SolidColorBrush(background);
        bg.Freeze();
        _windowBackground = bg;
    }
}
