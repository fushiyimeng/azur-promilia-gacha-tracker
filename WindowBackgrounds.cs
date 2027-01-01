using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GachaDesktop;

/// <summary>Settings for the main window background (custom image or character artwork). Only
/// local-state/background.json is used, so it never enters the update manifest or user data exports.</summary>
internal sealed record WindowBackgroundSettings(string Provider = "theme", string? Path = null, double Opacity = 0.35, string Stretch = "UniformToFill");

/// <summary>Extension point for additional background sources (random artwork, slideshow, etc.).</summary>
internal interface IWindowBackgroundProvider
{
    string Id { get; }
    Brush? CreateBrush(WindowBackgroundSettings settings);
}

/// <summary>Resolves and applies the configured window background. Built in: theme background, custom image
/// and character artwork. Additional providers can be registered with Register().</summary>
internal static class WindowBackgrounds
{
    private static readonly string SettingsFile = Path.Combine(AppContext.BaseDirectory, "local-state", "background.json");
    private static readonly List<IWindowBackgroundProvider> Providers = [];
    private static readonly ConditionalWeakTable<Window, Border> Layers = new();

    internal static WindowBackgroundSettings Settings { get; private set; } = new();

    internal static void Initialize()
    {
        if (Providers.Count == 0)
        {
            Register(new FileBackgroundProvider("image"));
            Register(new FileBackgroundProvider("art"));
        }
        if (!File.Exists(SettingsFile)) return;
        try
        {
            WindowBackgroundSettings? saved = CaptureSettings.Read<WindowBackgroundSettings>(SettingsFile);
            if (saved is not null) Settings = saved;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or IOException or InvalidDataException or UnauthorizedAccessException) { }
    }

    internal static void Register(IWindowBackgroundProvider provider)
    {
        if (Providers.All(existing => !string.Equals(existing.Id, provider.Id, StringComparison.OrdinalIgnoreCase)))
            Providers.Add(provider);
    }

    internal static void SetCustomImage(string path)
    {
        Settings = new WindowBackgroundSettings("image", path, Settings.Opacity, Settings.Stretch);
        Save();
    }

    internal static void SetArtwork(string path)
    {
        Settings = new WindowBackgroundSettings("art", path, Settings.Opacity, Settings.Stretch);
        Save();
    }

    /// <summary>Resolves a stored image path against the application directory (absolute paths stay as-is).</summary>
    internal static string? ResolvePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!Path.IsPathRooted(path)) path = Path.Combine(AppContext.BaseDirectory, path);
        return File.Exists(path) ? path : null;
    }

    internal static void Clear()
    {
        Settings = new WindowBackgroundSettings();
        Save();
    }

    internal static void SetOpacity(double opacity)
    {
        Settings = Settings with { Opacity = Math.Clamp(opacity, 0.0, 1.0) };
        Save();
    }

    private static void Save()
    {
        try { CaptureSettings.Write(SettingsFile, Settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Applies the configured background to a window. The theme brush stays on the window itself and
    /// custom artwork is inserted as a non-interactive bottom layer, so translucent images blend with the
    /// current light/dark background instead of the desktop.</summary>
    internal static void Apply(Window window)
    {
        window.SetResourceReference(Window.BackgroundProperty, "ThemeWindowBg");
        Brush? brush = ResolveBrush();
        if (brush is null)
        {
            if (Layers.TryGetValue(window, out Border? existing))
            {
                (existing.Parent as Panel)?.Children.Remove(existing);
                Layers.Remove(window);
            }
            return;
        }
        if (window.Content is not Panel panel)
        {
            window.Background = brush;
            return;
        }
        if (!Layers.TryGetValue(window, out Border? layer))
        {
            layer = new Border { IsHitTestVisible = false, ClipToBounds = true };
            Layers.Add(window, layer);
        }
        layer.Background = brush;
        if (panel.Children.Contains(layer)) return;
        if (panel is Grid grid)
        {
            Grid.SetRowSpan(layer, Math.Max(1, grid.RowDefinitions.Count));
            Grid.SetColumnSpan(layer, Math.Max(1, grid.ColumnDefinitions.Count));
        }
        panel.Children.Insert(0, layer);
    }

    private static Brush? ResolveBrush()
    {
        if (string.Equals(Settings.Provider, "theme", StringComparison.OrdinalIgnoreCase)) return null;
        IWindowBackgroundProvider? provider = Providers.FirstOrDefault(item =>
            string.Equals(item.Id, Settings.Provider, StringComparison.OrdinalIgnoreCase));
        return provider?.CreateBrush(Settings);
    }

    private sealed class FileBackgroundProvider : IWindowBackgroundProvider
    {
        public FileBackgroundProvider(string id) => Id = id;

        public string Id { get; }

        public Brush? CreateBrush(WindowBackgroundSettings settings)
        {
            try
            {
                string? path = ResolvePath(settings.Path);
                if (path is null) return null;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                Stretch stretch = settings.Stretch?.ToLowerInvariant() switch
                {
                    "uniform" => Stretch.Uniform,
                    "fill" => Stretch.Fill,
                    "none" => Stretch.None,
                    _ => Stretch.UniformToFill,
                };
                var brush = new ImageBrush(bitmap) { Stretch = stretch, Opacity = Math.Clamp(settings.Opacity, 0.0, 1.0) };
                brush.Freeze();
                return brush;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException) { return null; }
        }
    }
}
