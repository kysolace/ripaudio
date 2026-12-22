using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ripAudio;

internal static class ToolUpdater
{
    private const string GitHubApi = "https://api.github.com/repos/";

    private static readonly string UpdatedToolsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ripAudio",
        "UpdatedTools");

    private static readonly string VersionFile =
        Path.Combine(UpdatedToolsDirectory, "tool-versions.json");

    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly SemaphoreSlim UpdateLock = new(1, 1);

    private sealed record ReleaseAsset(
        string Url,
        string? Digest);

    private sealed record ReleaseInfo(
        string Tag,
        Dictionary<string, ReleaseAsset> Assets);

    private sealed class ToolVersions
    {
        public string? YtDlp { get; set; }
        public string? Deno { get; set; }
        public string? FFmpeg { get; set; }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(30)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "ripAudio-ToolUpdater/1.0");

        client.DefaultRequestHeaders.Accept.ParseAdd(
            "application/vnd.github+json");

        return client;
    }

    public static async Task CheckAndUpdateAsync()
    {
        await UpdateLock.WaitAsync();

        try
        {
            Directory.CreateDirectory(UpdatedToolsDirectory);

            var versions = await LoadVersionsAsync();

            // Update each tool independently.
            await TryUpdateAsync(
                "yt-dlp",
                () => UpdateYtDlpAsync(versions));

            await TryUpdateAsync(
                "Deno",
                () => UpdateDenoAsync(versions));

            await TryUpdateAsync(
                "FFmpeg",
                () => UpdateFFmpegAsync(versions));
        }
        catch (Exception ex)
        {
            Log($"Updater error: {ex}");
        }
        finally
        {
            UpdateLock.Release();
        }
    }

    private static async Task TryUpdateAsync(
        string name,
        Func<Task> update)
    {
        try
        {
            await update();
        }
        catch (Exception ex)
        {
            Log($"{name} update failed: {ex.Message}");
        }
    }

    private static async Task<ToolVersions> LoadVersionsAsync()
    {
        try
        {
            if (File.Exists(VersionFile))
            {
                var json = await File.ReadAllTextAsync(VersionFile);

                return JsonSerializer.Deserialize<ToolVersions>(json)
                    ?? new ToolVersions();
            }
        }
        catch (Exception ex)
        {
            Log($"Could not read tool versions: {ex.Message}");
        }

        return new ToolVersions();
    }

    private static async Task SaveVersionsAsync(ToolVersions versions)
    {
        var json = JsonSerializer.Serialize(
            versions,
            new JsonSerializerOptions { WriteIndented = true });

        var temporary = VersionFile + ".new";

        await File.WriteAllTextAsync(temporary, json);

        File.Move(temporary, VersionFile, true);
    }

    private static async Task<ReleaseInfo> GetLatestReleaseAsync(
        string repository)
    {
        var url = $"{GitHubApi}{repository}/releases/latest";

        using var response = await Http.GetAsync(url);

        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var root = document.RootElement;

        var tag = root.GetProperty("tag_name").GetString()
            ?? throw new InvalidOperationException("Missing release tag.");

        var assets = new Dictionary<string, ReleaseAsset>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();

            var downloadUrl = asset
                .GetProperty("browser_download_url")
                .GetString();

            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(downloadUrl))
                continue;

            string? digest = null;

            if (asset.TryGetProperty("digest", out var digestElement) &&
                digestElement.ValueKind == JsonValueKind.String)
            {
                digest = digestElement.GetString();
            }

            assets[name] = new ReleaseAsset(downloadUrl, digest);
        }

        return new ReleaseInfo(tag, assets);
    }

    private static async Task DownloadAssetAsync(
        ReleaseAsset asset,
        string destination)
    {
        using var response = await Http.GetAsync(
            asset.Url,
            HttpCompletionOption.ResponseHeadersRead);

        response.EnsureSuccessStatusCode();

        await using (var input = await response.Content.ReadAsStreamAsync())
        await using (var output = new FileStream(
            destination,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            true))
        {
            await input.CopyToAsync(output);
        }

        // Verify the downloaded file when GitHub provides a SHA-256 digest.
        if (!string.IsNullOrWhiteSpace(asset.Digest))
        {
            var parts = asset.Digest.Split(':', 2);

            if (parts.Length == 2 &&
                parts[0].Equals("sha256", StringComparison.OrdinalIgnoreCase))
            {
                await using var stream = File.OpenRead(destination);

                var hash = await SHA256.HashDataAsync(stream);

                var actual = Convert.ToHexString(hash);

                if (!actual.Equals(parts[1], StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "Downloaded file failed SHA-256 verification.");
                }
            }
        }
    }

    private static async Task ExtractExeAsync(
        string zipPath,
        string exeName,
        string destination)
    {
        using var archive = ZipFile.OpenRead(zipPath);

        var entry = archive.Entries.FirstOrDefault(e =>
            Path.GetFileName(e.FullName).Equals(
                exeName,
                StringComparison.OrdinalIgnoreCase));

        if (entry is null)
            throw new InvalidDataException($"{exeName} was not found in the archive.");

        await using var input = entry.Open();

        await using var output = new FileStream(
            destination,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            true);

        await input.CopyToAsync(output);
    }

    private static void ValidateExe(string path)
    {
        var info = new FileInfo(path);

        if (!info.Exists || info.Length < 1024)
            throw new InvalidDataException("Downloaded executable is missing or too small.");

        using var stream = File.OpenRead(path);

        if (stream.ReadByte() != 'M' || stream.ReadByte() != 'Z')
            throw new InvalidDataException("Downloaded file is not a valid Windows executable.");
    }

    private static async Task InstallExeAsync(
        string source,
        string exeName)
    {
        ValidateExe(source);

        var destination = Path.Combine(
            UpdatedToolsDirectory,
            exeName);

        var temporary = destination + ".new";

        File.Copy(source, temporary, true);

        ValidateExe(temporary);

        File.Move(temporary, destination, true);
    }

    private static async Task UpdateYtDlpAsync(ToolVersions versions)
    {
        var release = await GetLatestReleaseAsync("yt-dlp/yt-dlp");

        var destination = Path.Combine(
            UpdatedToolsDirectory,
            "yt-dlp.exe");

        if (versions.YtDlp == release.Tag && File.Exists(destination))
            return;

        if (!release.Assets.TryGetValue("yt-dlp.exe", out var asset))
            throw new InvalidOperationException("yt-dlp.exe release asset not found.");

        var temp = Path.Combine(
            Path.GetTempPath(),
            $"ripAudio-ytdlp-{Guid.NewGuid():N}");

        try
        {
            await DownloadAssetAsync(asset, temp);

            await InstallExeAsync(temp, "yt-dlp.exe");

            versions.YtDlp = release.Tag;
            await SaveVersionsAsync(versions);

            Log($"Updated yt-dlp to {release.Tag}");
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static async Task UpdateDenoAsync(ToolVersions versions)
    {
        var release = await GetLatestReleaseAsync("denoland/deno");

        var destination = Path.Combine(
            UpdatedToolsDirectory,
            "deno.exe");

        if (versions.Deno == release.Tag && File.Exists(destination))
            return;

        const string assetName = "deno-x86_64-pc-windows-msvc.zip";

        if (!release.Assets.TryGetValue(assetName, out var asset))
            throw new InvalidOperationException("Deno Windows release asset not found.");

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"ripAudio-deno-{Guid.NewGuid():N}");

        Directory.CreateDirectory(tempDirectory);

        try
        {
            var zip = Path.Combine(tempDirectory, "deno.zip");
            var exe = Path.Combine(tempDirectory, "deno.exe");

            await DownloadAssetAsync(asset, zip);
            await ExtractExeAsync(zip, "deno.exe", exe);
            await InstallExeAsync(exe, "deno.exe");

            versions.Deno = release.Tag;
            await SaveVersionsAsync(versions);

            Log($"Updated Deno to {release.Tag}");
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, true);
        }
    }

    private static async Task UpdateFFmpegAsync(ToolVersions versions)
    {
        var release = await GetLatestReleaseAsync("BtbN/FFmpeg-Builds");

        var ffmpegDestination = Path.Combine(
            UpdatedToolsDirectory,
            "ffmpeg.exe");

        var ffprobeDestination = Path.Combine(
            UpdatedToolsDirectory,
            "ffprobe.exe");

        if (versions.FFmpeg == release.Tag &&
            File.Exists(ffmpegDestination) &&
            File.Exists(ffprobeDestination))
            return;

        const string assetName = "ffmpeg-master-latest-win64-gpl.zip";

        if (!release.Assets.TryGetValue(assetName, out var asset))
            throw new InvalidOperationException("FFmpeg Windows release asset not found.");

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"ripAudio-ffmpeg-{Guid.NewGuid():N}");

        Directory.CreateDirectory(tempDirectory);

        try
        {
            var zip = Path.Combine(tempDirectory, "ffmpeg.zip");
            var ffmpeg = Path.Combine(tempDirectory, "ffmpeg.exe");
            var ffprobe = Path.Combine(tempDirectory, "ffprobe.exe");

            await DownloadAssetAsync(asset, zip);

            await ExtractExeAsync(zip, "ffmpeg.exe", ffmpeg);
            await ExtractExeAsync(zip, "ffprobe.exe", ffprobe);

            ValidateExe(ffmpeg);
            ValidateExe(ffprobe);

            await InstallExeAsync(ffmpeg, "ffmpeg.exe");
            await InstallExeAsync(ffprobe, "ffprobe.exe");

            versions.FFmpeg = release.Tag;
            await SaveVersionsAsync(versions);

            Log($"Updated FFmpeg and FFprobe to {release.Tag}");
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, true);
        }
    }

    private static void Log(string message)
    {
        try
        {
            var logPath = Path.Combine(
                UpdatedToolsDirectory,
                "updater.log");

            Directory.CreateDirectory(UpdatedToolsDirectory);

            File.AppendAllText(
                logPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
