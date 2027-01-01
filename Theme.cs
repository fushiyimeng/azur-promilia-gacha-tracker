using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GachaDesktop;

/// <summary>Application color theme (light/dark). Brushes are published to Application.Resources
/// so XAML can use DynamicResource and dialogs pick up the current palette when created.</summary>
internal static class Theme
{
    internal static readonly string[] Modes = ["light", "dark"];
    private static readonly string FileName = Path.Combine(AppContext.BaseDirectory, "local-state", "theme.json");

    private static readonly Dictionary<string, (Color Light, Color Dark)> Palette = new()
    {
        ["ThemeWindowBg"] = (Hex(0xFFFFFFFF), Hex(0xFF141821)),
        ["ThemeWindowFg"] = (Hex(0xFF1B293C), Hex(0xFFE8ECF4)),
        ["ThemeMuted"] = (Hex(0xFF60718A), Hex(0xFF9CA8BA)),
        ["ThemeCardBg"] = (Hex(0xFFF4F7FB), Hex(0xFF1E2430)),
        ["ThemeCardBorder"] = (Hex(0xFFE0E7F0), Hex(0xFF303A4A)),
        ["ThemeNavBg"] = (Hex(0xFFF4F7FA), Hex(0xFF191E27)),
        ["ThemeNavBorder"] = (Hex(0xFFE7EDF5), Hex(0xFF29303D)),
        ["ThemeInputBg"] = (Hex(0xFFFFFFFF), Hex(0xFF121720)),
        ["ThemeInputBorder"] = (Hex(0xFFDCE6F2), Hex(0xFF3A4558)),
        ["ThemeButtonBg"] = (Hex(0xFFEDF4FF), Hex(0xFF263043)),
        ["ThemeButtonFg"] = (Hex(0xFF245BB5), Hex(0xFFA9C7FF)),
        ["ThemeButtonBorder"] = (Hex(0xFFD8E5F8), Hex(0xFF3C4D68)),
        ["ThemeMenuFg"] = (Hex(0xFF40516B), Hex(0xFFC8D2E2)),
        ["ThemePrimaryBg"] = (Hex(0xFF2865C8), Hex(0xFF3F7BE0)),
        ["ThemePrimaryFg"] = (Hex(0xFFFFFFFF), Hex(0xFFFFFFFF)),
        ["ThemeAccent"] = (Hex(0xFF245FC4), Hex(0xFF86B4FF)),
        ["ThemeAccentSoftBg"] = (Hex(0xFFE9F1FE), Hex(0xFF22314C)),
        ["ThemeSelectedBg"] = (Hex(0xFFE5EEFC), Hex(0xFF2D3F5C)),
        ["ThemeSelectedFg"] = (Hex(0xFF245FC4), Hex(0xFFD6E5FF)),
        ["ThemeSelectedBorder"] = (Hex(0xFFA9C7F5), Hex(0xFF5C7FB0)),
        ["ThemeError"] = (Hex(0xFFB3261E), Hex(0xFFFF9C97)),
        ["ThemeTableBg"] = (Hex(0xFFFFFFFF), Hex(0xFF171C25)),
        ["ThemeTableAlt"] = (Hex(0xFFF7F9FD), Hex(0xFF1D232E)),
        ["ThemeTableBorder"] = (Hex(0xFFE0E7F0), Hex(0xFF313A4A)),
        ["ThemeTableHeaderBg"] = (Hex(0xFFF4F7FB), Hex(0xFF232A36)),
        ["ThemeTableHeaderFg"] = (Hex(0xFF1B293C), Hex(0xFFE1E7F2)),
        ["ThemeLogBg"] = (Hex(0xFFFAFCFF), Hex(0xFF11161E)),
        ["ThemeTabBg"] = (Hex(0xFFF4F7FB), Hex(0xFF232A36)),
        ["ThemeSuccessBg"] = (Hex(0xFFDFF2E8), Hex(0xFF1E382B)),
        ["ThemeSuccessFg"] = (Hex(0xFF246846), Hex(0xFF8ED9AD)),
        ["ThemeStatBlue"] = (Hex(0xFF245FC4), Hex(0xFF84B4FF)),
        ["ThemeStatGold"] = (Hex(0xFF9A6111), Hex(0xFFE6B864)),
        ["ThemeStatAverage"] = (Hex(0xFF384D71), Hex(0xFFB9C8E3)),
        ["ThemeValueCardBg"] = (Hex(0xFFFFF4DF), Hex(0xFF332B1B)),
        ["ThemeValueFg"] = (Hex(0xFF865318), Hex(0xFFE1B16B)),
        ["ThemeLuckBg"] = (Hex(0xFFFFF0E5), Hex(0xFF35251F)),
        ["ThemeLuckLabel"] = (Hex(0xFF894F39), Hex(0xFFE5B6A0)),
        ["ThemeLuckFg"] = (Hex(0xFF9D462F), Hex(0xFFF3A78E)),
        ["ThemePoolTitle"] = (Hex(0xFF293F60), Hex(0xFFDDE7F7)),
        ["ThemeAvatarBg"] = (Hex(0xFFF3ECE1), Hex(0xFF2D2A23)),
        ["ThemeAvatarFg"] = (Hex(0xFF7B571F), Hex(0xFFE4C488)),
        ["ThemeAvatarCountBg"] = (Hex(0xFFFFF4D9), Hex(0xFF3A301C)),
        ["ThemeAvatarCountFg"] = (Hex(0xFF815512), Hex(0xFFECC780)),
        ["ThemeArtPlaceholderBg"] = (Hex(0xFFF2F6FA), Hex(0xFF232B38)),
        // Luck tag text uses dark green/red; keep a light pill in both themes for contrast.
        ["ThemeChipBg"] = (Hex(0xF5FFFFFF), Hex(0xF0FFFFFF)),
        ["ThemeSelection"] = (Hex(0xFFB8D4FF), Hex(0xFF3E5C8E)),
    };

    internal static string Mode { get; private set; } = "light";
    internal static bool IsDark => Mode == "dark";

    internal static Brush WindowBackground => Brush("ThemeWindowBg");
    internal static Brush Foreground => Brush("ThemeWindowFg");
    internal static Brush Muted => Brush("ThemeMuted");
    internal static Brush Card => Brush("ThemeCardBg");
    internal static Brush CardBorder => Brush("ThemeCardBorder");
    internal static Brush InputBackground => Brush("ThemeInputBg");
    internal static Brush InputBorder => Brush("ThemeInputBorder");
    internal static Brush ButtonBackground => Brush("ThemeButtonBg");
    internal static Brush ButtonForeground => Brush("ThemeButtonFg");
    internal static Brush ButtonBorder => Brush("ThemeButtonBorder");
    internal static Brush MenuForeground => Brush("ThemeMenuFg");
    internal static Brush Primary => Brush("ThemePrimaryBg");
    internal static Brush PrimaryForeground => Brush("ThemePrimaryFg");
    internal static Brush Accent => Brush("ThemeAccent");
    internal static Brush Error => Brush("ThemeError");
    internal static Brush SelectedBackground => Brush("ThemeSelectedBg");
    internal static Brush SelectedForeground => Brush("ThemeSelectedFg");
    internal static Brush SelectedBorder => Brush("ThemeSelectedBorder");
    internal static Brush TableBackground => Brush("ThemeTableBg");
    internal static Brush TableAlternating => Brush("ThemeTableAlt");
    internal static Brush TableBorder => Brush("ThemeTableBorder");
    internal static Brush LogBackground => Brush("ThemeLogBg");

    private static Color Hex(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    internal static void Initialize()
    {
        if (File.Exists(FileName))
        {
            try
            {
                string saved = CaptureSettings.Read<string>(FileName);
                if (Modes.Contains(saved)) Mode = saved;
            }
            catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        Apply();
    }

    internal static void Save(string mode)
    {
        if (!Modes.Contains(mode)) mode = "light";
        Mode = mode;
        try { CaptureSettings.Write(FileName, mode); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Apply();
    }

    internal static void Apply()
    {
        if (Application.Current is not { } app) return;
        foreach (var (key, colors) in Palette)
            app.Resources[key] = new SolidColorBrush(IsDark ? colors.Dark : colors.Light);
    }

    internal static Brush Brush(string key) =>
        Application.Current?.Resources[key] as Brush ?? Brushes.Transparent;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Uses the DWM immersive dark-mode title bar when available so the window chrome matches
    /// the selected theme. Failures are ignored on systems without the attribute.</summary>
    internal static void ApplyTitleBar(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int value = IsDark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref value, sizeof(int));
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
