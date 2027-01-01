using System.Diagnostics;
using System.IO;

namespace GachaDesktop;

/// <summary>Recognizes Azur Promilia game clients across regional distributions and launchers.</summary>
internal static class GameProcessDetector
{
    // Launchers, updaters, mod tools, anti-cheat helpers and crash handlers often live in the same
    // folders or share the game's name; they must not be mistaken for the running game client.
    private static readonly string[] HelperTokens =
    [
        "launcher", "gamelauncher", "updater", "installer", "uninstall", "modmanager",
        "optimizer", "toolbox", "crashhandler", "crashreport", "anticheat", "aceguard",
        "sguard", "acetray", "guard", "repair", "patcher", "trainer", "injector",
        "overlay", "editor", "service", "helper", "browser", "wiki"
    ];

    // Only used by the window-title fallback; a browser/chat window mentioning the game is not the game.
    private static readonly string[] NonGameTokens =
    [
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "iexplore", "webkit",
        "wechat", "weixin", "wecom", "qq", "tim", "discord", "telegram", "steam", "explorer",
        "gachadesktop", "dotnet", "powershell", "pwsh", "code", "notepad", "vlc", "mpv",
        "potplayer", "bilibili", "weibo"
    ];

    internal static int[] GameProcessIds()
    {
        var ids = new List<int>();
        int self = Environment.ProcessId;
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == self) continue;
                string? file = null;
                try { file = process.MainModule?.FileName; }
                catch (Exception) { }
                string title = "";
                try { title = process.MainWindowTitle; }
                catch (Exception) { }
                if (IsGameProcess(process.ProcessName, file, process.MainWindowHandle != IntPtr.Zero, title))
                    ids.Add(process.Id);
            }
            catch (Exception) { }
        }
        return ids.ToArray();
    }

    /// <summary>Full image paths of running game clients (used to locate the game's own logs).</summary>
    internal static string[] GameProcessPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int self = Environment.ProcessId;
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == self) continue;
                string? file;
                try { file = process.MainModule?.FileName; }
                catch (Exception) { continue; }
                if (string.IsNullOrWhiteSpace(file)) continue;
                string title = "";
                try { title = process.MainWindowTitle; }
                catch (Exception) { }
                if (IsGameProcess(process.ProcessName, file, process.MainWindowHandle != IntPtr.Zero, title))
                    paths.Add(file);
            }
            catch (Exception) { }
        }
        return paths.ToArray();
    }

    internal static bool IsGameProcess(string? processName, string? executablePath, bool hasWindow, string? windowTitle = null)
    {
        string name = Compact(processName);
        string fileName = Compact(Path.GetFileNameWithoutExtension(executablePath ?? ""));
        if (IsExcluded(name) || IsExcluded(fileName)) return false;

        // Known regional clients: AzurPromilia.exe, AzurPromiliaJP.exe, AzurPromiliaTC.exe,
        // AzurPromiliaGlobal.exe, Promilia*.exe, AZUPRO_JP.exe and similar variants.
        if (name.Contains("azurpromilia") || fileName.Contains("azurpromilia")) return true;
        if (name.Contains("promilia") || fileName.Contains("promilia")) return true;
        if (name.StartsWith("azupro", StringComparison.Ordinal) || fileName.StartsWith("azupro", StringComparison.Ordinal)) return true;

        // Unknown executable name inside a known game folder (e.g. AZUPRO_JP\game.exe or
        // AzurPromilia_TC_game\AzurPromiliaTC.exe). Require a visible main window so background
        // helpers in the same directory are not counted as the game.
        if (hasWindow && !string.IsNullOrWhiteSpace(executablePath))
        {
            foreach (string segment in executablePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                string directory = Compact(segment);
                if (directory.Length == 0) continue;
                if (directory.Contains("azurpromilia") || directory.Contains("promilia")) return true;
                if (directory.StartsWith("azupro", StringComparison.Ordinal) && directory.Length > "azupro".Length) return true;
            }
        }

        // Last resort: localized game window titles, excluding our own app and known non-game apps.
        string titleCompact = Compact(windowTitle);
        if (titleCompact.Length == 0 || titleCompact.Contains("抽卡数据管理工具") || titleCompact.Contains("抽卡分析")) return false;
        if (titleCompact.Contains("azurpromilia") || titleCompact.Contains("蓝色星原") || titleCompact.Contains("藍色星原")
            || titleCompact.Contains("アズールプロミリア") || titleCompact.Contains("아주르프로밀리아")
            || titleCompact.Contains("프로밀리아")) return true;
        return false;
    }

    private static bool IsExcluded(string compactName) =>
        compactName.Length > 0 && (HelperTokens.Any(token => compactName.Contains(token, StringComparison.Ordinal))
            || NonGameTokens.Any(token => compactName.Contains(token, StringComparison.Ordinal)));

    private static string Compact(string? value) =>
        string.Concat((value ?? "").Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
