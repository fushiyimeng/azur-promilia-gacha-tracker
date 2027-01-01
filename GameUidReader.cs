using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace GachaDesktop;

/// <summary>
/// Reads the account UID from the running game's own session log.
/// The old (3&lt;&lt;32)+player_id formula only works for the CN region; JP uses
/// a different high word, so the game's roleUid line is the authoritative source.
/// </summary>
internal static class GameUidReader
{
    private static readonly Regex RoleUidPattern = new(@"roleUid[=\[\s]+(?<uid>\d{4,32})", RegexOptions.Compiled);
    private static readonly Regex JsonRoleUidPattern = new(@"""game_role_id"":""(?<uid>\d{4,32})""", RegexOptions.Compiled);

    internal static string? TryReadUid()
    {
        foreach (string executable in GameProcessDetector.GameProcessPaths())
        {
            try
            {
                string? gameRoot = Path.GetDirectoryName(executable);
                if (string.IsNullOrEmpty(gameRoot)) continue;
                string logDirectory = Path.Combine(gameRoot, "PersistentDataPath", "Log");
                if (!Directory.Exists(logDirectory)) continue;
                FileInfo? newest = new DirectoryInfo(logDirectory).GetFiles("MJLog_*.log")
                    .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault();
                if (newest is null) continue;
                string? uid = ReadUidFromLog(newest.FullName);
                if (uid is not null) return uid;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return null;
    }

    internal static string? ReadUidFromLog(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string? uid = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            Match match = RoleUidPattern.Match(line);
            if (!match.Success) match = JsonRoleUidPattern.Match(line);
            if (match.Success) uid = match.Groups["uid"].Value;
        }
        return uid is not null && uid.Length is >= 4 and <= 32 && uid.All(char.IsDigit) ? uid : null;
    }
}
