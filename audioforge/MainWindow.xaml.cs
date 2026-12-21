using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AudioForge;

public partial class MainWindow : Window
{
    private readonly List<string> _videoFiles = [];
    private CancellationTokenSource? _operationCts;
    private bool _busy;
    private int _urlBitrate = 320;
    private int _videoBitrate = 320;
    private string _outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "anyMP3");
    private string OutputDirectory => _outputDirectory;
    private string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "anyMP3", "settings.json");

    private sealed class AppSettings
    {
        public string? OutputDirectory { get; set; }
    }

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();
        Directory.CreateDirectory(OutputDirectory);
        UpdateBitrateButtons(true);
        UpdateBitrateButtons(false);
    }

    private void FromUrlTab_Click(object sender, RoutedEventArgs e) => ShowPage(true);
    private void FromVideoTab_Click(object sender, RoutedEventArgs e) => ShowPage(false);

    private void ShowPage(bool showUrl)
    {
        UrlPage.Visibility = showUrl ? Visibility.Visible : Visibility.Collapsed;
        VideoPage.Visibility = showUrl ? Visibility.Collapsed : Visibility.Visible;
        var active = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#123326"));
        var inactive = (Brush)FindResource("Panel");
        var accent = (Brush)FindResource("Accent");
        var stroke = (Brush)FindResource("Stroke");
        FromUrlTab.Background = showUrl ? active : inactive;
        FromUrlTab.BorderBrush = showUrl ? accent : stroke;
        FromVideoTab.Background = showUrl ? inactive : active;
        FromVideoTab.BorderBrush = showUrl ? stroke : accent;
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (UrlPlaceholder is not null)
            UrlPlaceholder.Visibility = string.IsNullOrEmpty(UrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private static readonly object ToolExtractLock = new();
    private static readonly Dictionary<string, string> ExtractedTools = new(StringComparer.OrdinalIgnoreCase);

    private static string? ExtractBundledTool(string exeName)
    {
        lock (ToolExtractLock)
        {
            if (ExtractedTools.TryGetValue(exeName, out var cachedPath) && File.Exists(cachedPath))
                return cachedPath;

            var resourceName = $"AudioForge.Tools.{exeName}";
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (resource is null) return null;

            var toolDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "anyMP3", "Tools");

            Directory.CreateDirectory(toolDirectory);
            var destination = Path.Combine(toolDirectory, exeName);
            var temporary = destination + ".new";

            using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                resource.CopyTo(output);

            File.Move(temporary, destination, true);
            ExtractedTools[exeName] = destination;
            return destination;
        }
    }

    private static string? FindTool(string exeName)
    {
        var bundled = ExtractBundledTool(exeName);
        if (bundled is not null) return bundled;

        var local = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(local)) return local;

        var tools = Path.Combine(AppContext.BaseDirectory, "tools", exeName);
        if (File.Exists(tools)) return tools;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }

        return null;
    }

    private void Header_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? current = e.OriginalSource as DependencyObject;

        while (current is not null)
        {
            if (current is Button) return;

            if (current is Visual)
                current = VisualTreeHelper.GetParent(current);
            else if (current is System.Windows.Media.Media3D.Visual3D)
                current = VisualTreeHelper.GetParent(current);
            else
                break;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); }
            catch (InvalidOperationException) { }
        }
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private async void DownloadMp3_Click(object sender, RoutedEventArgs e) => await DownloadFromUrlAsync("mp3");
    private async void DownloadWav_Click(object sender, RoutedEventArgs e) => await DownloadFromUrlAsync("wav");

    private async Task DownloadFromUrlAsync(string format)
    {
        try
        {
            await DownloadFromUrlCoreAsync(format);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Error";
            MessageBox.Show(ex.Message, "anyMP3 download error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task DownloadFromUrlCoreAsync(string format)
    {
        var url = UrlBox.Text.Trim();

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            MessageBox.Show("Paste a valid http or https media URL.", "Invalid URL", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var ytdlp = FindTool("yt-dlp.exe");
        var ffmpeg = FindTool("ffmpeg.exe");
        var deno = FindTool("deno.exe");

        if (ytdlp is null || ffmpeg is null)
        {
            ShowMissingTools();
            return;
        }

        if (uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase))
        {
            if (deno is null)
            {
                MessageBox.Show("YouTube support requires the Deno JavaScript runtime. Add deno.exe to AudioForge\\AudioForge\\tools and rebuild. See README.md.",
                    "Deno runtime required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        var suggestedTitle = await GetMediaTitleAsync(ytdlp, url, deno) ?? GetFallbackTitle(uri);

        foreach (var invalid in Path.GetInvalidFileNameChars())
            suggestedTitle = suggestedTitle.Replace(invalid, '_');

        var extension = format == "mp3" ? ".mp3" : ".wav";

        var saveDialog = new SaveFileDialog
        {
            Title = $"Save {format.ToUpperInvariant()} file",
            Filter = format == "mp3" ? "MP3 audio|*.mp3" : "WAV audio|*.wav",
            DefaultExt = extension,
            AddExtension = true,
            FileName = suggestedTitle + extension,
            InitialDirectory = Directory.Exists(OutputDirectory)
                ? OutputDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            OverwritePrompt = true
        };

        if (saveDialog.ShowDialog(this) != true) return;

        var outputTemplate = Path.Combine(
            Path.GetDirectoryName(saveDialog.FileName)!,
            Path.GetFileNameWithoutExtension(saveDialog.FileName) + ".%(ext)s");

        var args = new List<string>
        {
            "--no-playlist",
            "--newline",
            "--progress",
            "--concurrent-fragments", "8",
            "--progress-template", "download:AF_PROGRESS:%(progress._percent)s",
            "--format", "bestaudio/best",
            "--extract-audio",
            "--audio-format", format,
            "--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!,
            "--output", outputTemplate
        };

        if (format == "mp3")
        {
            args.Add("--audio-quality");
            args.Add($"{_urlBitrate}K");
        }

        if (deno is not null)
        {
            args.Add("--js-runtimes");
            args.Add($"deno:{deno}");
        }

        args.Add("--remote-components");
        args.Add("ejs:github");
        args.Add("--");
        args.Add(url);

        await RunProcessAsync(
            ytdlp,
            args,
            format == "mp3" ? "Downloading and encoding MP3…" : "Downloading and extracting WAV…",
            parseProgress: true);
    }

    private async void ConvertMp3_Click(object sender, RoutedEventArgs e) => await ConvertVideosAsync("mp3");
    private async void ConvertWav_Click(object sender, RoutedEventArgs e) => await ConvertVideosAsync("wav");

    private async Task ConvertVideosAsync(string format)
    {
        if (_videoFiles.Count == 0)
        {
            MessageBox.Show("Drop one or more video files into the box, or click it to browse.",
                "No files selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var ffmpeg = FindTool("ffmpeg.exe");

        if (ffmpeg is null)
        {
            ShowMissingTools();
            return;
        }

        var files = _videoFiles.ToArray();
        var selections = new List<(string Input, string Output)>();
        var extension = format == "mp3" ? ".mp3" : ".wav";

        foreach (var input in files)
        {
            var dialog = new SaveFileDialog
            {
                Title = $"Save converted {format.ToUpperInvariant()} file",
                Filter = format == "mp3" ? "MP3 audio|*.mp3" : "WAV audio|*.wav",
                DefaultExt = extension,
                AddExtension = true,
                FileName = Path.GetFileNameWithoutExtension(input) + extension,
                InitialDirectory = Directory.Exists(OutputDirectory)
                    ? OutputDirectory
                    : Path.GetDirectoryName(input),
                OverwritePrompt = true
            };

            if (dialog.ShowDialog(this) != true) break;

            selections.Add((input, dialog.FileName));
        }

        if (selections.Count == 0) return;

        var succeeded = 0;

        await BeginOperationAsync(
            format == "mp3" ? "Converting video to MP3…" : "Extracting audio to WAV…",
            async token =>
            {
                for (var i = 0; i < selections.Count; i++)
                {
                    token.ThrowIfCancellationRequested();

                    var (input, output) = selections[i];

                    var args = new List<string>
                    {
                        "-hide_banner", "-y",
                        "-i", input,
                        "-vn",
                        "-map", "0:a:0",
                        "-map_metadata", "0"
                    };

                    if (format == "mp3")
                        args.AddRange(["-c:a", "libmp3lame", "-b:a", $"{_videoBitrate}k"]);
                    else
                        args.AddRange(["-c:a", "pcm_s32le"]);

                    args.Add(output);

                    var ok = await RunChildProcessAsync(
                        ffmpeg, args, token, false, i + 1, selections.Count);

                    if (ok) succeeded++;
                }
            });

        if (StatusText.Text != "Error" && StatusText.Text != "Cancelled")
        {
            StatusText.Text = "Done";
        }
    }

    private static string GetFallbackTitle(Uri uri)
    {
        var segment = uri.Segments.LastOrDefault()?.Trim('/');

        if (!string.IsNullOrWhiteSpace(segment))
        {
            try { segment = Uri.UnescapeDataString(segment); }
            catch { }

            var withoutExtension = Path.GetFileNameWithoutExtension(segment);

            if (!string.IsNullOrWhiteSpace(withoutExtension) && withoutExtension.Length > 2)
                return withoutExtension;
        }

        return "audio";
    }

    private static async Task<string?> GetMediaTitleAsync(string ytdlp, string url, string? deno)
    {
        Process? process = null;

        try
        {
            var psi = new ProcessStartInfo(ytdlp)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("--no-playlist");
            psi.ArgumentList.Add("--no-warnings");

            if (!string.IsNullOrWhiteSpace(deno))
            {
                psi.ArgumentList.Add("--js-runtimes");
                psi.ArgumentList.Add($"deno:{deno}");
            }

            psi.ArgumentList.Add("--remote-components");
            psi.ArgumentList.Add("ejs:github");
            psi.ArgumentList.Add("--get-title");
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(url);

            process = Process.Start(psi);

            if (process is null) return null;

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();

            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                try { process.Kill(true); }
                catch { }

                return null;
            }

            await Task.WhenAll(outputTask, errorTask);

            if (process.ExitCode != 0) return null;

            return outputTask.Result
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim();
        }
        catch
        {
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private async Task RunProcessAsync(string executable, List<string> args, string status, bool parseProgress)
    {
        await BeginOperationAsync(status, async token =>
        {
            await RunChildProcessAsync(executable, args, token, parseProgress, 1, 1);
        });
    }

    private async Task BeginOperationAsync(string status, Func<CancellationToken, Task> operation)
    {
        if (_busy) return;

        _busy = true;
        _operationCts = new CancellationTokenSource();

        SetControlsEnabled(false);

        StatusText.Text = status;
        StatusText.Foreground = System.Windows.Media.Brushes.LightGreen;

        Progress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
        Progress.Value = 0;
        Progress.IsIndeterminate = status.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase);

        try
        {
            await operation(_operationCts.Token);

            if (!_operationCts.IsCancellationRequested)
            {
                Progress.Value = 100;
                StatusText.Text = "Done";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Cancelled";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Error";
            MessageBox.Show(ex.Message, "anyMP3 error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            _busy = false;

            Progress.IsIndeterminate = false;
            SetControlsEnabled(true);
        }
    }

    private async Task<bool> RunChildProcessAsync(
        string executable,
        List<string> args,
        CancellationToken token,
        bool parseProgress,
        int item,
        int total)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        process.Start();

        using var registration = token.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(true);
            }
            catch { }
        });

        var stdoutBuffer = new System.Text.StringBuilder();
        var stderrBuffer = new System.Text.StringBuilder();

        async Task ReadLinesAsync(StreamReader reader, System.Text.StringBuilder buffer, bool isErrorStream)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                buffer.AppendLine(line);

                if (parseProgress)
                {
                    var match = Regex.Match(
                        line,
                        @"^\s*(?:\[download\]\s*)?AF_PROGRESS:(?<p>\d+(?:\.\d+)?)%?\s*$");

                    if (match.Success &&
                        double.TryParse(
                            match.Groups["p"].Value,
                            System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var p))
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            var target = Math.Clamp(p, Progress.Value, 100);

                            Progress.IsIndeterminate = false;

                            Progress.BeginAnimation(
                                System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                                new DoubleAnimation(Progress.Value, target, TimeSpan.FromMilliseconds(180))
                                {
                                    EasingFunction = new QuadraticEase
                                    {
                                        EasingMode = EasingMode.EaseOut
                                    }
                                });

                            StatusText.Text = $"Downloading · {target:0}%";
                        });
                    }
                }
                else
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        StatusText.Text = total > 1
                            ? $"Converting {item} of {total}…"
                            : "Converting…";

                        Progress.IsIndeterminate = true;
                    });
                }
            }
        }

        var readOut = ReadLinesAsync(process.StandardOutput, stdoutBuffer, false);
        var readErr = ReadLinesAsync(process.StandardError, stderrBuffer, true);

        await Task.WhenAll(readOut, readErr);
        await process.WaitForExitAsync(token);

        if (process.ExitCode != 0)
        {
            var message = stderrBuffer.ToString();

            if (string.IsNullOrWhiteSpace(message))
                message = stdoutBuffer.ToString();

            if (message.Contains("403", StringComparison.OrdinalIgnoreCase) &&
                message.Contains("youtube", StringComparison.OrdinalIgnoreCase))
            {
                message += "\n\nYouTube refused this request (HTTP 403). Confirm Deno and yt-dlp are current. Some videos may additionally require a valid PO Token or authorized account session; anyMP3 does not bypass those restrictions.";
            }

            if (string.IsNullOrWhiteSpace(message))
                message = $"The process exited with code {process.ExitCode}.";

            throw new InvalidOperationException(Tail(message, 1800));
        }

        return true;
    }

    private static string Tail(string value, int max) =>
        value.Length <= max ? value : value[^max..];

    private void UrlBitrate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button &&
            int.TryParse(button.Tag?.ToString(), out var bitrate))
        {
            _urlBitrate = bitrate;
            UpdateBitrateButtons(true);
        }
    }

    private void VideoBitrate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button &&
            int.TryParse(button.Tag?.ToString(), out var bitrate))
        {
            _videoBitrate = bitrate;
            UpdateBitrateButtons(false);
        }
    }

    private void UpdateBitrateButtons(bool urlGroup)
    {
        var selected = urlGroup ? _urlBitrate : _videoBitrate;

        var names = urlGroup
            ? new[] { "Url320Button", "Url256Button", "Url192Button", "Url128Button", "Url96Button" }
            : new[] { "Video320Button", "Video256Button", "Video192Button", "Video128Button", "Video96Button" };

        foreach (var name in names)
        {
            if (FindName(name) is not Button button) continue;

            var isSelected = int.TryParse(button.Tag?.ToString(), out var value) && value == selected;

            button.Background = isSelected
                ? new SolidColorBrush(Color.FromRgb(18, 51, 38))
                : new SolidColorBrush(Color.FromRgb(23, 26, 30));

            button.BorderBrush = isSelected
                ? new SolidColorBrush(Color.FromRgb(33, 201, 130))
                : new SolidColorBrush(Color.FromRgb(48, 54, 60));

            button.BorderThickness = new Thickness(1);
        }
    }

    private void SetBitrateButtonsEnabled(bool enabled)
    {
        foreach (var name in new[]
        {
            "Url320Button", "Url256Button", "Url192Button", "Url128Button", "Url96Button",
            "Video320Button", "Video256Button", "Video192Button", "Video128Button", "Video96Button"
        })
        {
            if (FindName(name) is Button button)
                button.IsEnabled = enabled;
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        UrlBox.IsEnabled = enabled;
        DownloadMp3Button.IsEnabled = enabled;
        DownloadWavButton.IsEnabled = enabled;
        ConvertMp3Button.IsEnabled = enabled;
        ConvertWavButton.IsEnabled = enabled;

        SetBitrateButtonsEnabled(enabled);
        DropZone.IsEnabled = enabled;
    }

    private void ShowMissingTools()
    {
        MessageBox.Show(
            "This build does not contain the media tools. Add yt-dlp.exe and ffmpeg.exe to the project tools folder and rebuild, or place them beside anyMP3.exe / on PATH. See README.md for setup instructions.",
            "Required tools not found",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        var accepted = paths
            .Where(File.Exists)
            .Where(p => !p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var file in accepted)
        {
            if (!_videoFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
                _videoFiles.Add(file);
        }

        SelectedFilesPanel.Visibility = _videoFiles.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        ClearFilesButton.Visibility = _videoFiles.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        DropLabel.Text = _videoFiles.Count == 0
            ? "Drop video files here or click to browse"
            : $"{_videoFiles.Count} video file(s) selected";

        SelectedFilesText.Text = string.Join("\n", _videoFiles.Select(Path.GetFileName));
    }

    private void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select video files",
            Multiselect = true,
            Filter = "Video and media files|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv;*.mpeg;*.mpg;*.ts;*.m2ts;*.3gp;*.ogv|All files|*.*"
        };

        if (dialog.ShowDialog() == true)
            AddFiles(dialog.FileNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e) =>
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;

    private void DropZone_DragOver(object sender, DragEventArgs e) =>
        Window_DragOver(sender, e);

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            AddFiles(files);
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            AddFiles(files);
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        _videoFiles.Clear();
        SelectedFilesText.Text = string.Empty;
        SelectedFilesPanel.Visibility = Visibility.Collapsed;
        ClearFilesButton.Visibility = Visibility.Collapsed;
        DropLabel.Text = "Drop video files here or click to browse";
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return;

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile));

            if (!string.IsNullOrWhiteSpace(settings?.OutputDirectory) &&
                Directory.Exists(settings.OutputDirectory))
            {
                _outputDirectory = settings.OutputDirectory;
            }
        }
        catch
        {
            // Use the default Music\anyMP3 folder if settings are missing or unreadable.
        }
    }

    private void SaveSettings()
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsFile)!;
            Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(
                new AppSettings { OutputDirectory = OutputDirectory },
                new JsonSerializerOptions { WriteIndented = true });

            File.WriteAllText(SettingsFile, json);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"The output folder was changed, but the preference could not be saved.\n\n{ex.Message}",
                "anyMP3",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ChooseOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose anyMP3 output folder",
            InitialDirectory = Directory.Exists(OutputDirectory)
                ? OutputDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            _outputDirectory = dialog.FolderName;
            Directory.CreateDirectory(OutputDirectory);
            SaveSettings();
        }
    }

    private void OpenOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(OutputDirectory);

        Process.Start(new ProcessStartInfo("explorer.exe", OutputDirectory)
        {
            UseShellExecute = true
        });
    }
}
