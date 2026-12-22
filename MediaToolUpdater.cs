using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace ripAudio;

public static class MediaToolUpdater
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly string AppDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ripAudio");

    private static readonly string UpdatedToolsDirectory =
        Path.Combine(AppDataDirectory, "UpdatedTools");

    private static readonly string VersionsFile =
        Path.Combine(UpdatedToolsDirectory, "versions.json");

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ripAudio-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd(
            "application/vnd.github+json");

        return client;
    }

    public static async Task CheckForUpdatesAsync()
    {
        try
        {
            Directory.CreateDirectory(UpdatedToolsDirectory);

            var versions = await LoadVersionsAsync();

            await UpdateSingleToolAsync(
                versions,
                "yt-dlp",
                "yt-dlp/yt-dlp",
                "yt-dlp.exe",
                "yt-dlp.exe",
                "--version");

            await UpdateSingleToolAsync(
                versions,
                "deno",
                "denoland/deno",
                "deno-x86_64-pc-windows-msvc.zip",
                "deno.exe",
                "--version",
                "deno.exe");

            await UpdateFfmpegAsync(versions);

            await SaveVersionsAsync(versions);
        }
        catch
        {
            // Tool update failures must never prevent ripAudio from running.
        }
    }

    private static async Task UpdateSingleToolAsync(
        Dictionary<string, string> versions,
        string key,
        string repository,
        string assetName,
        string executableName,
        string validationArgument,
        string? zipExecutableName = null)
    {
        try
        {
            var release = await GetLatestReleaseAsync(repository);

            if (versions.TryGetValue(key, out var installedVersion) &&
                installedVersion == release.Tag)
            {
                return;
            }

            var assetUrl = release.Assets
                .FirstOrDefault(a =>
                    string.Equals(
                        a.Name,
                        assetName,
                        StringComparison.OrdinalIgnoreCase))
                ?.DownloadUrl;

            if (string.IsNullOrWhiteSpace(assetUrl))
                return;

            var temporaryDirectory = Path.Combine(
                AppDataDirectory,
                "ToolUpdateTemp",
                Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(temporaryDirectory);

            try
            {
                var downloadedFile = Path.Combine(
                    temporaryDirectory,
                    assetName);

                await DownloadFileAsync(assetUrl, downloadedFile);

                string executablePath;

                if (zipExecutableName is not null)
                {
                    var extractedPath = Path.Combine(
                        temporaryDirectory,
                        zipExecutableName);

                    using var archive = ZipFile.OpenRead(downloadedFile);

                    var entry = archive.Entries.FirstOrDefault(e =>
                        string.Equals(
                            Path.GetFileName(e.FullName),
                            zipExecutableName,
                            StringComparison.OrdinalIgnoreCase));

                    if (entry is null)
                        return;

                    await using (var input = entry.Open())
                    await using (var output = File.Create(extractedPath))
                    {
                        await input.CopyToAsync(output);
                    }

                    executablePath = extractedPath;
                }
                else
                {
                    executablePath = downloadedFile;
                }

                if (!await ValidateExecutableAsync(
                    executablePath,
                    validationArgument))
                {
                    return;
                }

                var destination = Path.Combine(
                    UpdatedToolsDirectory,
                    executableName);

                await InstallExecutableAsync(
                    executablePath,
                    destination);

                versions[key] = release.Tag;
            }
            finally
            {
                TryDeleteDirectory(temporaryDirectory);
            }
        }
        catch
        {
            // Retry this tool on the next application launch.
        }
    }

    private static async Task UpdateFfmpegAsync(
        Dictionary<string, string> versions)
    {
        const string key = "ffmpeg";
        const string repository = "FFmpeg-Builds/FFmpeg-Builds";
        const string assetName = "ffmpeg-master-latest-win64-gpl.zip";

        try
        {
            var release = await GetLatestReleaseAsync(repository);

            if (versions.TryGetValue(key, out var installedVersion) &&
                installedVersion == release.Tag)
            {
                return;
            }

            var assetUrl = release.Assets
                .FirstOrDefault(a =>
                    string.Equals(
                        a.Name,
                        assetName,
                        StringComparison.OrdinalIgnoreCase))
                ?.DownloadUrl;

            if (string.IsNullOrWhiteSpace(assetUrl))
                return;

            var temporaryDirectory = Path.Combine(
                AppDataDirectory,
                "ToolUpdateTemp",
                Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(temporaryDirectory);

            try
            {
                var archivePath = Path.Combine(
                    temporaryDirectory,
                    assetName);

                await DownloadFileAsync(assetUrl, archivePath);

                var stagedFfmpeg = Path.Combine(
                    temporaryDirectory,
                    "ffmpeg.exe");

                var stagedFfprobe = Path.Combine(
                    temporaryDirectory,
                    "ffprobe.exe");

                using (var archive = ZipFile.OpenRead(archivePath))
                {
                    var ffmpegEntry = archive.Entries.FirstOrDefault(e =>
                        string.Equals(
                            Path.GetFileName(e.FullName),
                            "ffmpeg.exe",
                            StringComparison.OrdinalIgnoreCase));

                    var ffprobeEntry = archive.Entries.FirstOrDefault(e =>
                        string.Equals(
                            Path.GetFileName(e.FullName),
                            "ffprobe.exe",
                            StringComparison.OrdinalIgnoreCase));

                    if (ffmpegEntry is null || ffprobeEntry is null)
                        return;

                    await using (var input = ffmpegEntry.Open())
                    await using (var output = File.Create(stagedFfmpeg))
                    {
                        await input.CopyToAsync(output);
                    }

                    await using (var input = ffprobeEntry.Open())
                    await using (var output = File.Create(stagedFfprobe))
                    {
                        await input.CopyToAsync(output);
                    }
                }

                if (!await ValidateExecutableAsync(stagedFfmpeg, "-version") ||
                    !await ValidateExecutableAsync(stagedFfprobe, "-version"))
                {
                    return;
                }

                var destinationFfmpeg = Path.Combine(
                    UpdatedToolsDirectory,
                    "ffmpeg.exe");

                var destinationFfprobe = Path.Combine(
                    UpdatedToolsDirectory,
                    "ffprobe.exe");

                InstallExecutablePair(
                    stagedFfmpeg,
                    destinationFfmpeg,
                    stagedFfprobe,
                    destinationFfprobe);

                versions[key] = release.Tag;
            }
            finally
            {
                TryDeleteDirectory(temporaryDirectory);
            }
        }
        catch
        {
            // Retry FFmpeg on the next application launch.
        }
    }

    private static async Task<bool> ValidateExecutableAsync(
        string executablePath,
        string argument)
    {
        try
        {
            using var process = new Process();

            process.StartInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = argument,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (!process.Start())
                return false;

            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(20));

            await process.WaitForExitAsync(timeout.Token);

            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task InstallExecutableAsync(
        string source,
        string destination)
    {
        var backup = destination + ".backup";
        var hadOriginal = File.Exists(destination);

        try
        {
            if (hadOriginal)
                File.Move(destination, backup, true);

            File.Move(source, destination, true);

            if (File.Exists(backup))
                File.Delete(backup);
        }
        catch
        {
            if (File.Exists(destination))
                File.Delete(destination);

            if (File.Exists(backup))
                File.Move(backup, destination, true);

            throw;
        }
    }

    private static void InstallExecutablePair(
        string sourceFirst,
        string destinationFirst,
        string sourceSecond,
        string destinationSecond)
    {
        var backupFirst = destinationFirst + ".backup";
        var backupSecond = destinationSecond + ".backup";

        var firstBackedUp = false;
        var secondBackedUp = false;
        var firstInstalled = false;
        var secondInstalled = false;

        try
        {
            if (File.Exists(destinationFirst))
            {
                File.Move(destinationFirst, backupFirst, true);
                firstBackedUp = true;
            }

            if (File.Exists(destinationSecond))
            {
                File.Move(destinationSecond, backupSecond, true);
                secondBackedUp = true;
            }

            File.Move(sourceFirst, destinationFirst, true);
            firstInstalled = true;

            File.Move(sourceSecond, destinationSecond, true);
            secondInstalled = true;

            if (File.Exists(backupFirst))
                File.Delete(backupFirst);

            if (File.Exists(backupSecond))
                File.Delete(backupSecond);
        }
        catch
        {
            if (firstInstalled && File.Exists(destinationFirst))
                File.Delete(destinationFirst);

            if (secondInstalled && File.Exists(destinationSecond))
                File.Delete(destinationSecond);

            if (firstBackedUp && File.Exists(backupFirst))
                File.Move(backupFirst, destinationFirst, true);

            if (secondBackedUp && File.Exists(backupSecond))
                File.Move(backupSecond, destinationSecond, true);

            throw;
        }
    }

    private static async Task DownloadFileAsync(
        string url,
        string destination)
    {
        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead);

        response.EnsureSuccessStatusCode();

        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = new FileStream(
            destination,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            useAsync: true);

        await input.CopyToAsync(output);
    }

    private static async Task<ReleaseInfo> GetLatestReleaseAsync(
        string repository)
    {
        var url =
            $"https://api.github.com/repos/{repository}/releases/latest";

        using var response = await Http.GetAsync(url);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync();

        using var document = await JsonDocument.ParseAsync(stream);

        var root = document.RootElement;

        var tag = root.GetProperty("tag_name").GetString();

        if (string.IsNullOrWhiteSpace(tag))
            throw new InvalidOperationException("Release tag is missing.");

        var assets = root.GetProperty("assets")
            .EnumerateArray()
            .Select(asset => new ReleaseAsset(
                asset.GetProperty("name").GetString() ?? "",
                asset.GetProperty("browser_download_url").GetString() ?? ""))
            .ToList();

        return new ReleaseInfo(tag, assets);
    }

    private static async Task<Dictionary<string, string>> LoadVersionsAsync()
    {
        try
        {
            if (!File.Exists(VersionsFile))
                return new Dictionary<string, string>();

            var json = await File.ReadAllTextAsync(VersionsFile);

            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                   ?? new Dictionary<string, string>();
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    private static async Task SaveVersionsAsync(
        Dictionary<string, string> versions)
    {
        var temporaryFile = VersionsFile + ".new";

        var json = JsonSerializer.Serialize(
            versions,
            new JsonSerializerOptions { WriteIndented = true });

        await File.WriteAllTextAsync(temporaryFile, json);

        File.Move(temporaryFile, VersionsFile, true);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
        catch
        {
        }
    }

    private sealed record ReleaseInfo(
        string Tag,
        List<ReleaseAsset> Assets);

    private sealed record ReleaseAsset(
        string Name,
        string DownloadUrl);
}
