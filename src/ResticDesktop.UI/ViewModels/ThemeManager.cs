using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace ResticDesktop.UI.ViewModels;

public static class ThemeManager
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ResticDesktop",
        "ui_settings.json");

    public static bool IsDarkMode { get; private set; } = LoadSavedDarkModePreference();

    private static bool LoadSavedDarkModePreference()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                if (doc.RootElement.TryGetProperty("is_dark_mode", out var val) &&
                    (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False))
                {
                    return val.GetBoolean();
                }
            }
        }
        catch { }
        return false;
    }

    private static void SavePreference(bool dark)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var dict = new Dictionary<string, object?>();
            if (File.Exists(SettingsPath))
            {
                try
                {
                    var existing = JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(SettingsPath));
                    if (existing != null) dict = existing;
                }
                catch { }
            }
            dict["is_dark_mode"] = dark;
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(dict));
        }
        catch { }
    }

    public static void SetTheme(bool dark, bool persist = true)
    {
        IsDarkMode = dark;
        if (persist)
        {
            SavePreference(dark);
        }

        var app = Application.Current;
        if (app == null) return;

        void ApplyUiResources()
        {
            ApplyToDictionary(app.Resources, dark);
            foreach (Window win in app.Windows)
            {
                ApplyToWindow(win, dark);
            }
        }

        var dispatcher = app.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            ApplyUiResources();
        }
        else if (dispatcher.Thread.IsAlive && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            dispatcher.Invoke(ApplyUiResources);
        }
    }

    public static void ToggleTheme() => SetTheme(!IsDarkMode, persist: true);

    public static void ApplyToWindow(Window window) => ApplyToWindow(window, IsDarkMode);

    public static void ApplyToWindow(Window window, bool dark)
    {
        ApplyToDictionary(window.Resources, dark);
        foreach (var dict in window.Resources.MergedDictionaries)
        {
            ApplyToDictionary(dict, dark);
        }
        if (window.Resources["BcaCanvasBrush"] is Brush bg)
        {
            window.Background = bg;
        }
    }

    private static void ApplyToDictionary(ResourceDictionary dict, bool dark)
    {
        if (SystemParameters.HighContrast)
        {
            dict["BcaSidebarBrush"] = SystemColors.WindowBrush;
            dict["BcaHeroBannerBrush"] = SystemColors.WindowBrush;
            dict["BcaCanvasBrush"] = SystemColors.WindowBrush;
            dict["BcaCardBrush"] = SystemColors.WindowBrush;
            dict["BcaSubtleSurfaceBrush"] = SystemColors.WindowBrush;
            dict["BcaHoverSurfaceBrush"] = SystemColors.HighlightBrush;
            dict["BcaIconShadeBrush"] = SystemColors.WindowBrush;
            dict["BcaBorderBrush"] = SystemColors.WindowTextBrush;
            dict["BcaBorderStrongBrush"] = SystemColors.WindowTextBrush;
            dict["BcaDividerBrush"] = SystemColors.WindowTextBrush;
            dict["BcaGridHeaderBgBrush"] = SystemColors.WindowBrush;
            dict["BcaGridRowSelectedBrush"] = SystemColors.HighlightBrush;
            dict["BcaGridGridlineBrush"] = SystemColors.GrayTextBrush;
            dict["BcaActiveNavBgBrush"] = SystemColors.HighlightBrush;
            dict["BcaTextPrimaryBrush"] = SystemColors.WindowTextBrush;
            dict["TaskInk"] = SystemColors.WindowTextBrush;
            dict["TaskCaption"] = SystemColors.WindowTextBrush;
            dict["TaskSelection"] = SystemColors.ControlBrush;
            dict["BcaTextBodyBrush"] = SystemColors.WindowTextBrush;
            dict["BcaTextSecondaryBrush"] = SystemColors.WindowTextBrush;
            dict["BcaTextMutedBrush"] = SystemColors.GrayTextBrush;
            dict["BcaPrimaryBrush"] = SystemColors.HighlightBrush;
            dict["BcaPrimaryHoverBrush"] = SystemColors.HighlightBrush;
            dict["BcaPrimaryPressedBrush"] = SystemColors.HighlightBrush;
            dict["BcaOnPrimaryBrush"] = SystemColors.HighlightTextBrush;
            dict["BcaActionLinkBrush"] = SystemColors.HotTrackBrush;
            dict["BcaTealBrush"] = SystemColors.WindowBrush;
            dict["BcaTealHoverBrush"] = SystemColors.HighlightBrush;
            dict["BcaTealPressedBrush"] = SystemColors.HighlightBrush;
            dict["BcaTealFgBrush"] = SystemColors.HotTrackBrush;
            dict["BcaTealBorderBrush"] = SystemColors.WindowTextBrush;
            dict["BcaSuccessBgBrush"] = SystemColors.WindowBrush;
            dict["BcaSuccessFgBrush"] = SystemColors.WindowTextBrush;
            dict["BcaWarningBgBrush"] = SystemColors.WindowBrush;
            dict["BcaWarningFgBrush"] = SystemColors.WindowTextBrush;
            dict["BcaDangerBgBrush"] = SystemColors.WindowBrush;
            dict["BcaDangerFgBrush"] = SystemColors.WindowTextBrush;
            dict["BcaFocusRingBrush"] = SystemColors.HighlightBrush;
            return;
        }

        if (dark)
        {
            // Option C · Minimalist Premium Dark Tokens
            SetBrush(dict, "BcaCanvasBrush", 0x11, 0x1B, 0x26);          // #111B26
            SetBrush(dict, "BcaSidebarBrush", 0x19, 0x26, 0x35);         // #192635
            SetBrush(dict, "BcaHeroBannerBrush", 0x19, 0x26, 0x35);      // #192635
            SetBrush(dict, "BcaCardBrush", 0x19, 0x26, 0x35);            // #192635
            SetBrush(dict, "BcaSubtleSurfaceBrush", 0x1F, 0x31, 0x45);   // #1F3145
            SetBrush(dict, "BcaHoverSurfaceBrush", 0x24, 0x38, 0x4E);    // #24384E
            SetBrush(dict, "BcaIconShadeBrush", 0x21, 0x36, 0x4C);       // #21364C
            SetBrush(dict, "BcaBorderBrush", 0x34, 0x43, 0x53);          // #344353
            SetBrush(dict, "BcaBorderStrongBrush", 0x45, 0x58, 0x6C);    // #45586C
            SetBrush(dict, "BcaDividerBrush", 0x30, 0x42, 0x53);         // #304253
            SetBrush(dict, "BcaGridHeaderBgBrush", 0x16, 0x22, 0x30);    // #162230
            SetBrush(dict, "BcaGridRowSelectedBrush", 0x20, 0x3D, 0x59); // #203D59
            SetBrush(dict, "BcaGridGridlineBrush", 0x2A, 0x3A, 0x4B);    // #2A3A4B
            SetBrush(dict, "BcaActiveNavBgBrush", 0x20, 0x3D, 0x59);     // #203D59
            SetBrush(dict, "TaskInk", 0xF3, 0xF3, 0xF3);
            SetBrush(dict, "TaskCaption", 0xBB, 0xC0, 0xC7);
            SetBrush(dict, "TaskSelection", 0x30, 0x3C, 0x48);
            SetBrush(dict, "BcaTextPrimaryBrush", 0xF1, 0xF7, 0xFD);     // #F1F7FD
            SetBrush(dict, "BcaTextBodyBrush", 0xDA, 0xEB, 0xFB);        // #DAEBFB
            SetBrush(dict, "BcaTextSecondaryBrush", 0xAB, 0xBF, 0xD1);   // #ABBFD1
            SetBrush(dict, "BcaTextMutedBrush", 0xAB, 0xBF, 0xD1);       // #ABBFD1
            SetBrush(dict, "BcaPrimaryBrush", 0x9D, 0xD0, 0xFF);         // #9DD0FF
            SetBrush(dict, "BcaPrimaryHoverBrush", 0xB5, 0xDC, 0xFF);    // #B5DCFF
            SetBrush(dict, "BcaPrimaryPressedBrush", 0x7E, 0xBF, 0xFA);  // #7EBFFA
            SetBrush(dict, "BcaOnPrimaryBrush", 0x0B, 0x2D, 0x4D);       // #0B2D4D
            SetBrush(dict, "BcaActionLinkBrush", 0x8F, 0xC8, 0xFF);      // #8FC8FF
            SetBrush(dict, "BcaTealBrush", 0x20, 0x3D, 0x59);
            SetBrush(dict, "BcaTealHoverBrush", 0x28, 0x4A, 0x6B);
            SetBrush(dict, "BcaTealPressedBrush", 0x31, 0x58, 0x7E);
            SetBrush(dict, "BcaTealFgBrush", 0x8F, 0xC8, 0xFF);
            SetBrush(dict, "BcaTealBorderBrush", 0x3A, 0x5E, 0x80);
            SetBrush(dict, "BcaSuccessBgBrush", 0x12, 0x2F, 0x29);
            SetBrush(dict, "BcaSuccessFgBrush", 0x75, 0xDF, 0xBB);       // #75DFBB
            SetBrush(dict, "BcaWarningBgBrush", 0x33, 0x27, 0x16);
            SetBrush(dict, "BcaWarningFgBrush", 0xFF, 0xCA, 0x81);       // #FFCA81
            SetBrush(dict, "BcaDangerBgBrush", 0x36, 0x1C, 0x22);
            SetBrush(dict, "BcaDangerFgBrush", 0xFF, 0xAC, 0xB1);        // #FFACB1
            SetBrush(dict, "BcaFocusRingBrush", 0x8F, 0xC8, 0xFF);       // #8FC8FF
        }
        else
        {
            // Option C · Minimalist Premium Light Tokens
            SetBrush(dict, "BcaCanvasBrush", 0xF6, 0xF8, 0xFB);          // #F6F8FB
            SetBrush(dict, "BcaSidebarBrush", 0xFF, 0xFF, 0xFF);         // #FFFFFF
            SetBrush(dict, "BcaHeroBannerBrush", 0xFF, 0xFF, 0xFF);      // #FFFFFF
            SetBrush(dict, "BcaCardBrush", 0xFF, 0xFF, 0xFF);            // #FFFFFF
            SetBrush(dict, "BcaSubtleSurfaceBrush", 0xF6, 0xF8, 0xFB);   // #F6F8FB
            SetBrush(dict, "BcaHoverSurfaceBrush", 0xED, 0xF3, 0xFA);    // #EDF3FA
            SetBrush(dict, "BcaIconShadeBrush", 0xF0, 0xF5, 0xFB);       // #F0F5FB
            SetBrush(dict, "BcaBorderBrush", 0xDF, 0xE6, 0xEF);          // #DFE6EF
            SetBrush(dict, "BcaBorderStrongBrush", 0xC5, 0xD2, 0xE0);    // #C5D2E0
            SetBrush(dict, "BcaDividerBrush", 0xEA, 0xF0, 0xF6);         // #EAF0F6
            SetBrush(dict, "BcaGridHeaderBgBrush", 0xF6, 0xF8, 0xFB);    // #F6F8FB
            SetBrush(dict, "BcaGridRowSelectedBrush", 0xE8, 0xF2, 0xFE); // #E8F2FE
            SetBrush(dict, "BcaGridGridlineBrush", 0xEA, 0xF0, 0xF6);    // #EAF0F6
            SetBrush(dict, "BcaActiveNavBgBrush", 0xE8, 0xF2, 0xFE);     // #E8F2FE
            SetBrush(dict, "TaskInk", 0x20, 0x20, 0x20);
            SetBrush(dict, "TaskCaption", 0x57, 0x5D, 0x64);
            SetBrush(dict, "TaskSelection", 0xEB, 0xF1, 0xF7);
            SetBrush(dict, "BcaTextPrimaryBrush", 0x11, 0x2F, 0x50);     // #112F50
            SetBrush(dict, "BcaTextBodyBrush", 0x19, 0x34, 0x51);        // #193451
            SetBrush(dict, "BcaTextSecondaryBrush", 0x55, 0x6B, 0x80);   // #556B80
            SetBrush(dict, "BcaTextMutedBrush", 0x55, 0x6B, 0x80);       // #556B80
            SetBrush(dict, "BcaPrimaryBrush", 0x07, 0x5C, 0xAE);         // #075CAE
            SetBrush(dict, "BcaPrimaryHoverBrush", 0x06, 0x4E, 0x94);    // #064E94
            SetBrush(dict, "BcaPrimaryPressedBrush", 0x05, 0x40, 0x7A);  // #05407A
            SetBrush(dict, "BcaOnPrimaryBrush", 0xFF, 0xFF, 0xFF);       // #FFFFFF
            SetBrush(dict, "BcaActionLinkBrush", 0x07, 0x5A, 0xAB);      // #075AAB
            SetBrush(dict, "BcaTealBrush", 0xE8, 0xF2, 0xFE);
            SetBrush(dict, "BcaTealHoverBrush", 0xD7, 0xE8, 0xFD);
            SetBrush(dict, "BcaTealPressedBrush", 0xC2, 0xDD, 0xFC);
            SetBrush(dict, "BcaTealFgBrush", 0x07, 0x5A, 0xAB);
            SetBrush(dict, "BcaTealBorderBrush", 0xBF, 0xD7, 0xF2);
            SetBrush(dict, "BcaSuccessBgBrush", 0xEC, 0xFA, 0xF5);
            SetBrush(dict, "BcaSuccessFgBrush", 0x11, 0x6F, 0x58);       // #116F58
            SetBrush(dict, "BcaWarningBgBrush", 0xFE, 0xF7, 0xEB);
            SetBrush(dict, "BcaWarningFgBrush", 0x96, 0x57, 0x00);       // #965700
            SetBrush(dict, "BcaDangerBgBrush", 0xFD, 0xF0, 0xF1);
            SetBrush(dict, "BcaDangerFgBrush", 0xAE, 0x34, 0x39);        // #AE3439
            SetBrush(dict, "BcaFocusRingBrush", 0x27, 0x92, 0xE1);       // #2792E1
        }
    }

    private static void SetBrush(ResourceDictionary dict, string key, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        dict[key] = brush;
    }
}
