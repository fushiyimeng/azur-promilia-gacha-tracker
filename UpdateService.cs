using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GachaDesktop;

internal sealed record UpdateAsset(string Name, string Url, long Size);

internal sealed record ReleaseInfo(string Tag, string Name, string Body, string HtmlUrl, Version Version,
    IReadOnlyList<UpdateAsset> Assets, string? ChecksumUrl)
{
    internal bool IsNewer => Version.CompareTo(UpdateService.CurrentVersion) > 0;
    internal string VersionText => Version.ToString(3);
}

internal sealed record UpdateManifestFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size);

internal sealed record UpdateManifestDelta(
    [property: JsonPropertyName("asset")] string Asset,
    [property: JsonPropertyName("files")] IReadOnlyList<string> Files);

internal sealed record UpdateManifest(
    [property: JsonPropertyName("format")] int Format,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("edition")] string Edition,
    [property: JsonPropertyName("base")] string BaseVersion,
    [property: JsonPropertyName("revision")] int Revision,
    [property: JsonPropertyName("fixes")] IReadOnlyList<string>? Fixes,
    [property: JsonPropertyName("features")] IReadOnlyList<string>? Features,
    [property: JsonPropertyName("files")] IReadOnlyList<UpdateManifestFile> Files,
    [property: JsonPropertyName("delta")] UpdateManifestDelta? Delta);

internal enum UpdatePlanKind { Full, Delta }

internal sealed record UpdatePlan(ReleaseInfo Release, string Edition, UpdatePlanKind Kind, UpdateAsset Asset,
    string? ChecksumUrl, UpdateManifest? Manifest = null, int FileCount = 0);

internal sealed record UpdateProgress(string Stage, int Percent);

internal sealed record PreparedDelta(string StagedRoot, string[] DeletePaths);

internal static class UpdateService
{
    private const string DefaultApiUrl = "https://api.github.com/repos/fushiyimeng/azur-promilia-gacha-tracker/releases/latest";
    internal const string InstalledManifestName = "update-manifest.json";
    private const int ManifestFormat = 1;
    private static int installedRevisionCache = -1;
    private static string ApiUrl => Environment.GetEnvironmentVariable("GACHA_UPDATE_API") is { Length: > 0 } url ? url : DefaultApiUrl;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static readonly (string Id, string LabelKey)[] EditionChoices =
    [
        ("full", "完整版"),
        ("lite", "轻量版"),
        ("netonly", "极简版（仅网络）"),
    ];

    internal static Version CurrentVersion
    {
        get
        {
            var version = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        }
    }

    internal static string CurrentVersionText => CurrentVersion.ToString(3);

    internal static string Edition
    {
        get
        {
            string root = AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(root, "network-only.txt"))) return "netonly";
            if (Directory.Exists(Path.Combine(root, "runtime", "dotnet"))) return "full";
            if (Directory.Exists(Path.Combine(root, "models"))) return "lite";
            if (Directory.Exists(Path.Combine(root, "runtime", "python"))) return "full";
            return "lite";
        }
    }

    internal static string EditionName(string edition) => EditionChoices.FirstOrDefault(e => e.Id == edition).LabelKey ?? edition;

    internal static string InstalledManifestPath => Path.Combine(AppContext.BaseDirectory, InstalledManifestName);

    /// <summary>Older manifests (v1.5.0) have no revision field; treat them as revision 1.</summary>
    internal static int RevisionOf(UpdateManifest manifest) => Math.Max(1, manifest.Revision);

    internal static int InstalledRevision()
    {
        if (installedRevisionCache >= 0) return installedRevisionCache;
        UpdateManifest? installed = ReadInstalledManifest();
        installedRevisionCache = installed is not null && IsValidInstalledManifest(installed) ? RevisionOf(installed) : 1;
        return installedRevisionCache;
    }

    internal static async Task<ReleaseInfo?> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
        request.Headers.UserAgent.ParseAdd("GachaDesktop-Updater/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        string? tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag) || !TryParseVersion(tag, out Version latest)) return null;
        string name = root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString() ?? tag : tag;
        string body = root.TryGetProperty("body", out var bodyElement) && bodyElement.ValueKind == JsonValueKind.String
            ? bodyElement.GetString() ?? "" : "";
        string html = root.TryGetProperty("html_url", out var htmlElement) && htmlElement.ValueKind == JsonValueKind.String
            ? htmlElement.GetString() ?? "" : "";

        var assets = new List<UpdateAsset>();
        if (root.TryGetProperty("assets", out var assetList) && assetList.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in assetList.EnumerateArray())
            {
                string? assetName = item.TryGetProperty("name", out var en) ? en.GetString() : null;
                string? url = item.TryGetProperty("browser_download_url", out var eu) ? eu.GetString() : null;
                if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(url)) continue;
                long size = item.TryGetProperty("size", out var es) && es.TryGetInt64(out long s) ? s : 0;
                assets.Add(new UpdateAsset(assetName, url, size));
            }
        }

        UpdateAsset? checksum = assets.FirstOrDefault(a =>
            a.Name.StartsWith("SHA256SUMS", StringComparison.OrdinalIgnoreCase)
            && a.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        return new ReleaseInfo(tag, name, body, html, latest, assets, checksum?.Url);
    }

    internal static UpdateAsset? FindFullAsset(ReleaseInfo release, string edition) =>
        release.Assets.FirstOrDefault(a =>
            a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && a.Name.Contains("-win-x64-" + edition, StringComparison.OrdinalIgnoreCase));

    internal static UpdateAsset? FindManifestAsset(ReleaseInfo release, string edition)
    {
        string expected = $"GachaDesktop-manifest-{edition}-v{release.VersionText}.json";
        return release.Assets.FirstOrDefault(a => a.Name.Equals(expected, StringComparison.OrdinalIgnoreCase));
    }

    internal static UpdatePlan? GetFullPlan(ReleaseInfo release, string edition)
    {
        if (EditionChoices.All(e => e.Id != edition)) return null;
        if (edition == Edition && !release.IsNewer) return null;
        UpdateAsset? full = FindFullAsset(release, edition);
        return full is null ? null : new UpdatePlan(release, edition, UpdatePlanKind.Full, full, release.ChecksumUrl);
    }

    internal static async Task<UpdatePlan?> BuildCurrentEditionPlanAsync(ReleaseInfo release, CancellationToken cancellationToken)
    {
        bool newer = release.IsNewer;
        bool sameVersion = release.Version.CompareTo(CurrentVersion) == 0;
        if (!newer && !sameVersion) return null;

        UpdateAsset? fullAsset = FindFullAsset(release, Edition);
        UpdatePlan? full = newer && fullAsset is not null
            ? new UpdatePlan(release, Edition, UpdatePlanKind.Full, fullAsset, release.ChecksumUrl)
            : null;
        if (newer && full is null) return null;

        UpdateAsset? manifestAsset = FindManifestAsset(release, Edition);
        if (manifestAsset is null) return full;
        UpdateManifest? manifest;
        try
        {
            manifest = await FetchManifestAsync(release, manifestAsset, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return full;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return full;
        }
        if (manifest is null || !IsValidTargetManifest(manifest, release.VersionText, Edition)) return full;

        UpdatePlan? fullWithNotes = full is null ? null : full with { Manifest = manifest };
        UpdatePlan? sameFull = sameVersion && fullAsset is not null
            ? new UpdatePlan(release, Edition, UpdatePlanKind.Full, fullAsset, release.ChecksumUrl, manifest)
            : null;
        UpdatePlan? fallback = newer ? fullWithNotes : sameFull;

        UpdateManifest? installed = ReadInstalledManifest();
        bool installedValid = installed is not null && IsValidInstalledManifest(installed)
            && installed.Version == CurrentVersionText && installed.Edition == Edition;
        // Same-version updates are only for a strictly newer manifest revision (hotfix/content update).
        if (sameVersion && (!installedValid || RevisionOf(manifest) <= RevisionOf(installed!))) return null;
        if (manifest.Delta is null) return fallback;
        if (!TryParseVersion(manifest.Version, out Version targetVersion) || targetVersion.Major != CurrentVersion.Major) return fallback;
        if (!TryParseVersion(manifest.BaseVersion, out Version baseVersion) || CurrentVersion < baseVersion) return fallback;
        if (!installedValid) return fallback;
        UpdateAsset? deltaAsset = FindDeltaAsset(release, manifest.Delta);
        if (deltaAsset is null) return fallback;
        (int Needed, bool Uncovered) coverage;
        try
        {
            coverage = await AssessDeltaCoverageAsync(manifest, manifest.Delta, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return fallback;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return fallback;
        }
        if (coverage.Uncovered) return fallback;
        if (coverage.Needed == 0)
        {
            // Local files already match the target revision (for example after a manual fix
            // or an interrupted apply). Only the installed manifest is stale; sync it instead
            // of making the user download the full package again.
            if (sameVersion)
            {
                TrySyncInstalledManifest(manifest);
                return null;
            }
            return fallback;
        }
        return new UpdatePlan(release, Edition, UpdatePlanKind.Delta, deltaAsset, release.ChecksumUrl, manifest, coverage.Needed);
    }

    private static UpdateAsset? FindDeltaAsset(ReleaseInfo release, UpdateManifestDelta delta)
    {
        if (string.IsNullOrWhiteSpace(delta.Asset)) return null;
        return release.Assets.FirstOrDefault(a => a.Name.Equals(delta.Asset, StringComparison.OrdinalIgnoreCase)
            && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    internal static UpdateManifest? ReadInstalledManifest()
    {
        try
        {
            string path = InstalledManifestPath;
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllText(path), ManifestJson);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static async Task<UpdateManifest?> FetchManifestAsync(ReleaseInfo release, UpdateAsset asset, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        request.Headers.UserAgent.ParseAdd("GachaDesktop-Updater/1.0");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        if (!string.IsNullOrWhiteSpace(release.ChecksumUrl))
        {
            string? expected = await FetchExpectedChecksumAsync(asset.Name, release.ChecksumUrl, timeout.Token);
            if (expected is null) throw new InvalidDataException(Lang.T("更新包校验文件中没有对应文件。"));
            string actual = Convert.ToHexString(SHA256.HashData(bytes));
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Lang.T("更新包 SHA-256 校验失败。"));
        }
        return JsonSerializer.Deserialize<UpdateManifest>(bytes, ManifestJson);
    }

    private static async Task<(int Needed, bool Uncovered)> AssessDeltaCoverageAsync(UpdateManifest manifest, UpdateManifestDelta delta, CancellationToken cancellationToken)
    {
        var deltaPaths = new HashSet<string>(delta.Files, StringComparer.OrdinalIgnoreCase);
        int needed = 0;
        int uncovered = 0;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4),
            CancellationToken = cancellationToken
        };
        await Parallel.ForEachAsync(manifest.Files, options, async (file, token) =>
        {
            if (await LocalFileMatchesAsync(file, token)) return;
            if (deltaPaths.Contains(file.Path)) Interlocked.Increment(ref needed);
            else Interlocked.Increment(ref uncovered);
        });
        if (Volatile.Read(ref uncovered) > 0) return (0, true);
        return (Volatile.Read(ref needed), false);
    }

    private static void TrySyncInstalledManifest(UpdateManifest manifest)
    {
        try
        {
            string text = JsonSerializer.Serialize(manifest, ManifestJson);
            File.WriteAllText(InstalledManifestPath, text, new UTF8Encoding(false));
            installedRevisionCache = RevisionOf(manifest);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    private static async Task<bool> LocalFileMatchesAsync(UpdateManifestFile file, CancellationToken cancellationToken)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar));
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Size) return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            return string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsValidTargetManifest(UpdateManifest? manifest, string version, string edition)
    {
        if (manifest is null || manifest.Format != ManifestFormat) return false;
        if (manifest.Revision < 0) return false;
        if (!string.Equals(manifest.Version, version, StringComparison.Ordinal)) return false;
        if (!string.Equals(manifest.Edition, edition, StringComparison.Ordinal)) return false;
        if (!TryParseVersion(manifest.BaseVersion, out Version baseVersion) || !TryParseVersion(manifest.Version, out Version targetVersion)
            || baseVersion > targetVersion) return false;
        if (!TryValidateFiles(manifest.Files, out HashSet<string> paths)) return false;
        if (!TryValidateNotes(manifest.Fixes) || !TryValidateNotes(manifest.Features)) return false;
        if (manifest.Delta is null) return true;
        if (string.IsNullOrWhiteSpace(manifest.Delta.Asset) || manifest.Delta.Asset.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !manifest.Delta.Asset.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        if (manifest.Delta.Files is null) return false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in manifest.Delta.Files)
        {
            if (!IsSafeManagedPath(path) || !paths.Contains(path) || !seen.Add(path)) return false;
        }
        return true;
    }

    private static bool IsValidInstalledManifest(UpdateManifest? manifest)
    {
        if (manifest is null || manifest.Format != ManifestFormat) return false;
        if (!TryParseVersion(manifest.Version, out _) || !TryParseVersion(manifest.BaseVersion, out _)) return false;
        if (EditionChoices.All(e => e.Id != manifest.Edition)) return false;
        return TryValidateFiles(manifest.Files, out _);
    }

    private static bool TryValidateFiles(IReadOnlyList<UpdateManifestFile>? files, out HashSet<string> paths)
    {
        paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (files is null || files.Count == 0) return false;
        foreach (UpdateManifestFile? file in files)
        {
            if (file is null || !IsSafeManagedPath(file.Path) || !paths.Add(file.Path) || file.Size < 0 || !IsSha256(file.Sha256))
                return false;
        }
        return true;
    }

    private static bool IsSha256(string? value)
    {
        if (value is null || value.Length != 64) return false;
        foreach (char ch in value)
            if (!Uri.IsHexDigit(ch)) return false;
        return true;
    }

    private static bool TryValidateNotes(IReadOnlyList<string>? notes) =>
        notes is null || notes.All(note => !string.IsNullOrWhiteSpace(note));

    private static bool IsSafeManagedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || path.Contains('\\') || path.StartsWith('/')) return false;
        if (Path.IsPathRooted(path)) return false;
        string[] parts = path.Split('/');
        if (parts.Any(part => part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return false;
        if (parts[0].Equals("local-state", StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Equals("collector/local_mitm_error.log", StringComparison.OrdinalIgnoreCase)) return false;
        return !path.Equals(InstalledManifestName, StringComparison.OrdinalIgnoreCase);
    }

    private static string UpdateRoot(string tag) =>
        Path.Combine(AppContext.BaseDirectory, "local-state", "updates", SafeDirectoryName(tag));

    internal static void ClearUpdateCache(string? tag = null)
    {
        try
        {
            string baseDirectory = Path.Combine(AppContext.BaseDirectory, "local-state", "updates");
            if (tag is null)
            {
                if (Directory.Exists(baseDirectory))
                {
                    foreach (string dir in Directory.GetDirectories(baseDirectory))
                    {
                        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
                return;
            }
            string root = UpdateRoot(tag);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static async Task<string> PrepareFullAsync(UpdatePlan plan, IProgress<UpdateProgress> progress,
        Func<bool>? pauseRequested, CancellationToken cancellationToken)
    {
        string root = UpdateRoot(plan.Release.Tag);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        string zipPath = Path.Combine(root, plan.Asset.Name);
        await DownloadAssetAsync(plan.Asset, zipPath, progress, pauseRequested, cancellationToken);
        progress.Report(new UpdateProgress("verify", 0));
        await VerifyChecksumAsync(zipPath, plan.Asset.Name, plan.ChecksumUrl, cancellationToken);

        progress.Report(new UpdateProgress("extract", 0));
        string extractDir = Path.Combine(root, "extract");
        await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true), cancellationToken);

        string? installRoot = File.Exists(Path.Combine(extractDir, "GachaDesktop.exe")) ? extractDir : null;
        if (installRoot is null)
            installRoot = Directory.EnumerateDirectories(extractDir).FirstOrDefault(dir => File.Exists(Path.Combine(dir, "GachaDesktop.exe")));
        if (installRoot is null) throw new InvalidDataException(Lang.T("更新包中没有找到 GachaDesktop.exe。"));

        try { File.Delete(zipPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return installRoot;
    }

    internal static async Task<PreparedDelta> PrepareDeltaAsync(UpdatePlan plan, IProgress<UpdateProgress> progress,
        Func<bool>? pauseRequested, CancellationToken cancellationToken)
    {
        if (plan.Manifest is not { Delta: not null } manifest || !IsValidTargetManifest(manifest, plan.Release.VersionText, plan.Edition))
            throw new InvalidDataException(Lang.T("小更新包格式无效。"));
        UpdateManifest? installed = ReadInstalledManifest();
        if (installed is null || !IsValidInstalledManifest(installed) || installed.Version != CurrentVersionText || installed.Edition != Edition)
            throw new InvalidDataException(Lang.T("当前安装文件清单不完整，无法使用小更新。"));

        string root = UpdateRoot(plan.Release.Tag);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        string zipPath = Path.Combine(root, plan.Asset.Name);
        await DownloadAssetAsync(plan.Asset, zipPath, progress, pauseRequested, cancellationToken);
        progress.Report(new UpdateProgress("verify", 0));
        await VerifyChecksumAsync(zipPath, plan.Asset.Name, plan.ChecksumUrl, cancellationToken);

        progress.Report(new UpdateProgress("extract", 0));
        string extractDir = Path.Combine(root, "extract");
        await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true), cancellationToken);
        string filesRoot = Path.Combine(extractDir, "files");
        if (!Directory.Exists(filesRoot)) throw new InvalidDataException(Lang.T("小更新包格式无效。"));

        var targetByPath = manifest.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var deltaPaths = new HashSet<string>(manifest.Delta!.Files, StringComparer.OrdinalIgnoreCase);
        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string actualFile in Directory.EnumerateFiles(filesRoot, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(filesRoot, actualFile).Replace('\\', '/');
            if (!IsSafeManagedPath(relative) || !deltaPaths.Contains(relative) || !extracted.Add(relative)
                || !targetByPath.TryGetValue(relative, out UpdateManifestFile? targetFile))
                throw new InvalidDataException(Lang.T("小更新包格式无效。"));
            var info = new FileInfo(actualFile);
            if (info.Length != targetFile.Size) throw new InvalidDataException(Lang.T("小更新包文件校验失败。"));
            string actualHash;
            await using (var stream = new FileStream(actualFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
                actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!string.Equals(actualHash, targetFile.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Lang.T("小更新包文件校验失败。"));
        }
        if (extracted.Count != deltaPaths.Count) throw new InvalidDataException(Lang.T("小更新包缺少文件。"));

        var targetPaths = targetByPath.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] deleted = installed.Files
            .Select(file => file.Path)
            .Where(path => !targetPaths.Contains(path) && IsSafeManagedPath(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string manifestText = JsonSerializer.Serialize(manifest, ManifestJson);
        await File.WriteAllTextAsync(Path.Combine(filesRoot, InstalledManifestName), manifestText, new UTF8Encoding(false), cancellationToken);
        try { File.Delete(zipPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return new PreparedDelta(filesRoot, deleted);
    }

    private static async Task DownloadAssetAsync(UpdateAsset asset, string destination,
        IProgress<UpdateProgress> progress, Func<bool>? pauseRequested, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        request.Headers.UserAgent.ParseAdd("GachaDesktop-Updater/1.0");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength is long length && length > 0 ? length : asset.Size;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        byte[] buffer = new byte[81920];
        long done = 0; int last = -1;
        progress.Report(new UpdateProgress("download", 0));
        while (true)
        {
            if (pauseRequested?.Invoke() == true)
            {
                while (pauseRequested.Invoke()) await Task.Delay(200, cancellationToken);
            }
            int read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            done += read;
            int percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
            if (percent != last) { last = percent; progress.Report(new UpdateProgress("download", percent)); }
        }
        if (total > 0 && done != total) throw new IOException(Lang.T("更新包下载不完整。"));
    }

    private static async Task<string?> FetchExpectedChecksumAsync(string fileName, string? checksumUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(checksumUrl)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, checksumUrl);
        request.Headers.UserAgent.ParseAdd("GachaDesktop-Updater/1.0");
        using var response = await Http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        string text = await response.Content.ReadAsStringAsync(cancellationToken);
        foreach (string line in text.Split('\n'))
        {
            string[] parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && string.Join(" ", parts.Skip(1)).TrimStart('*') == fileName) return parts[0];
        }
        return null;
    }

    private static async Task VerifyChecksumAsync(string path, string fileName, string? checksumUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(checksumUrl)) return;
        string? expected = await FetchExpectedChecksumAsync(fileName, checksumUrl, cancellationToken);
        if (expected is null) throw new InvalidDataException(Lang.T("更新包校验文件中没有对应文件。"));
        string actual;
        await using (var file = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Lang.T("更新包 SHA-256 校验失败。"));
    }

    internal static void ScheduleApply(UpdatePlan plan, string stagedRoot, string[] deletePaths, int parentProcessId)
    {
        string state = Path.Combine(AppContext.BaseDirectory, "local-state");
        string root = UpdateRoot(plan.Release.Tag);
        Directory.CreateDirectory(root);
        string log = Path.Combine(state, "update-apply.log");
        string script = Path.Combine(root, "apply-update.ps1");
        File.WriteAllText(script, BuildApplyScript(plan.Kind, stagedRoot, AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), root, log, parentProcessId, deletePaths), new UTF8Encoding(true));

        string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell)) powershell = "powershell.exe";
        var start = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetTempPath()
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        start.ArgumentList.Add("-WindowStyle");
        start.ArgumentList.Add("Hidden");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(script);
        Process.Start(start);
    }

    private static string BuildApplyScript(UpdatePlanKind kind, string stagedRoot, string appDir, string updateRoot, string log,
        int parentProcessId, string[] deletePaths)
    {
        static string Q(string value) => "'" + value.Replace("'", "''") + "'";
        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Stop'");
        script.AppendLine("$app = " + Q(appDir));
        script.AppendLine("$stage = " + Q(stagedRoot));
        script.AppendLine("$updateRoot = " + Q(updateRoot));
        script.AppendLine("$log = " + Q(log));
        script.AppendLine("$parent = " + parentProcessId);
        script.AppendLine("function Note([string]$m) { try { Add-Content -LiteralPath $log -Value ((Get-Date -Format 'HH:mm:ss') + ' ' + $m) -Encoding UTF8 } catch {} }");
        script.AppendLine("try {");
        script.AppendLine("    Note 'waiting for app exit'");
        script.AppendLine("    $deadline = (Get-Date).AddSeconds(120)");
        script.AppendLine("    while ((Get-Process -Id $parent -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 300 }");
        script.AppendLine("    Start-Sleep -Milliseconds 600");
        script.AppendLine("    Set-Location -LiteralPath $env:TEMP");
        script.AppendLine("    $localState = Join-Path $app 'local-state'");
        script.AppendLine("    Note 'robocopy start'");
        if (kind == UpdatePlanKind.Delta)
        {
            // /IS forces changed files to be copied even when their size and timestamp match the old file.
            // Delta entries use a fixed zip timestamp, so without /IS a same-size update (for example a
            // masked UID example in a comment) would be silently skipped by robocopy.
            script.AppendLine("    & robocopy.exe $stage $app /E /IS /XD $localState /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null");
            script.AppendLine("    $code = $LASTEXITCODE");
            script.AppendLine("    Note ('robocopy exit ' + $code)");
            script.AppendLine("    if ($code -ge 8) { throw ('robocopy failed: ' + $code) }");
            script.AppendLine("    $deleted = @(" + string.Join(",", deletePaths.Select(Q)) + ")");
            script.AppendLine("    foreach ($rel in $deleted) { try { $p = Join-Path $app ($rel.Replace('/', '\\')); if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force } } catch { Note ('delete failed: ' + $rel) } }");
        }
        else
        {
            script.AppendLine("    & robocopy.exe $stage $app /MIR /IS /XD $localState /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null");
            script.AppendLine("    $code = $LASTEXITCODE");
            script.AppendLine("    Note ('robocopy exit ' + $code)");
            script.AppendLine("    if ($code -ge 8) { throw ('robocopy failed: ' + $code) }");
        }
        script.AppendLine("    Note 'starting new app'");
        script.AppendLine("    Start-Process -FilePath (Join-Path $app 'GachaDesktop.exe')");
        script.AppendLine("    Start-Sleep -Seconds 2");
        script.AppendLine("    if (Test-Path -LiteralPath $updateRoot) { try { Remove-Item -LiteralPath $updateRoot -Recurse -Force -ErrorAction Stop } catch { Note ('cleanup skipped: ' + $_.Exception.Message) } }");
        script.AppendLine("} catch {");
        script.AppendLine("    Note ('ERROR: ' + $_.Exception.Message)");
        script.AppendLine("    try { Start-Process -FilePath (Join-Path $app 'GachaDesktop.exe') } catch {}");
        script.AppendLine("}");
        return script.ToString();
    }

    private static string SafeDirectoryName(string value) =>
        string.Concat(value.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));

    private static bool TryParseVersion(string tag, out Version version)
    {
        string text = tag.Trim();
        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text[1..];
        int cut = text.IndexOfAny(['-', '+']);
        if (cut >= 0) text = text[..cut];
        if (Version.TryParse(text, out Version? parsed))
        {
            version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }
}
