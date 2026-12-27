using System.IO;

namespace GachaDesktop;

/// <summary>极简版（仅网络获取）通过程序旁的 network-only.txt 识别。</summary>
internal static class AppMode
{
    internal static bool NetworkOnly { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "network-only.txt"));
}
