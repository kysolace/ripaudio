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

namespace ripAudio;

public partial class MainWindow : Window
{
    private string? _videoFile;
    private CancellationTokenSource? _operationCts;
    private bool _busy;
    private int _urlBitrate = 320;
    private int _videoBitrate = 320;
    private string _outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "ripAudio");

    // Main application updater state.
    private Velopack.UpdateManager? _updateManager;
    private Velopack.UpdateInfo? _availableUpdate;
    private bool _checkingForUpdates;
    private bool _updating;

    private string OutputDirectory => _outputDirectory;
    private string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "anyMP3", "settings.json");

    private sealed class AppSettings
    {
        public string? OutputDirectory { get; set; }
    }

    public MainWindow()
    {
        InitializeComponent();
        var helvetica = System.Windows.Media.Fonts.GetFontFamilies(
            new Uri("pack://application:,,,/"), "./fonts/helvetica.ttf").First();
        RipText.FontFamily = helvetica;
        AudioText.FontFamily = helvetica;

        DataObject.AddPastingHandler(UrlBox, UrlBox_Pasting);
        LoadSettings();
        Directory.CreateDirectory(OutputDirectory);
        UpdateBitrateButtons(true);
        UpdateBitrateButtons(false);

        _ = MediaToolUpdater.CheckForUpdatesAsync();

        // Check for independent media-tool updates in the background.
        _ = ToolUpdater.CheckAndUpdateAsync();
    }

    // ---------- Main application updater ----------

    public void InitializeUpdater()
    {
        try
        {
            _updateManager = new Velopack.UpdateManager(
                new Velopack.Sources.GithubSource(
                    "https://github.com/kysolace/ripaudio", null, false));

            // Automatically check for updates when the application starts.
            if (_updateManager.IsInstalled)
                _ = CheckForUpdatesAsync();
        }
        catch (Exception ex)
        {
            ShowUpdateError("Update initialization failed", ex);
        }
    }

    private async void UpdateActionButton_Click(
        object sender, RoutedEventArgs e)
    {
        if (_checkingForUpdates || _updating || _busy)
            return;

        if (_availableUpdate is not null)
            await DownloadAndApplyUpdateAsync();
        else
            await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_updateManager is null ||
            !_updateManager.IsInstalled ||
            _checkingForUpdates ||
            _updating ||
            _busy)
        {
            return;
        }

        _checkingForUpdates = true;
        UpdateActionButton.IsEnabled = false;

        UpdateActionText.Text = "Checking for updates...";
        UpdateActionText.Foreground = (Brush)FindResource("Muted");

        try
        {
            _availableUpdate = await _updateManager.CheckForUpdatesAsync();

            if (_availableUpdate is null)
            {
                UpdateActionText.Text = "Up to date";
                UpdateActionText.Foreground =
                    (Brush)FindResource("Muted");
            }
            else
            {
                UpdateActionText.Text = "Update available";
                UpdateActionText.Foreground =
                    new SolidColorBrush(Color.FromRgb(242, 201, 76));
            }

            StatusText.ToolTip = null;
        }
        catch (Exception ex)
        {
            _availableUpdate = null;

            UpdateActionText.Text = "Check for updates";
            UpdateActionText.Foreground =
                (Brush)FindResource("Muted");

            ShowUpdateError("Update check failed", ex);
        }
        finally
        {
            _checkingForUpdates = false;
            UpdateActionButton.IsEnabled = !_updating && !_busy;
        }
    }

    private async Task DownloadAndApplyUpdateAsync()
    {
        if (_updateManager is null ||
            _availableUpdate is null ||
            _updating ||
            _busy)
        {
            return;
        }

        _updating = true;

        SetControlsEnabled(false);

        UpdateActionText.Text = "Updating...";
        UpdateActionText.Foreground =
            (Brush)FindResource("Muted");

        // Reset the progress bar for the actual update download.
        Progress.BeginAnimation(
            System.Windows.Controls.Primitives.RangeBase.ValueProperty,
            null);

        Progress.IsIndeterminate = false;
        Progress.Value = 0;

        try
        {
            var update = _availableUpdate;

            // Download the update and report its actual percentage.
            await _updateManager.DownloadUpdatesAsync(update, percent =>
            {
                Dispatcher.Invoke(() =>
                {
                    Progress.Value = Math.Clamp(percent, 0, 100);
                });
            });

            Progress.IsIndeterminate = false;
            Progress.Value = 100;

            UpdateActionText.Text = "Done";
            UpdateActionText.Foreground =
                (Brush)FindResource("Accent");

            // Briefly display Done before restarting.
            await Task.Delay(650);

            // Silently install the update and restart ripAudio.
            _updateManager.WaitExitThenApplyUpdates(
                update,
                silent: true,
                restart: true);
        }
        catch (Exception ex)
        {
            _updating = false;
            _availableUpdate = null;

            UpdateActionText.Text = "Check for updates";
            UpdateActionText.Foreground =
                (Brush)FindResource("Muted");

            ShowUpdateError("Update failed", ex);

            Progress.IsIndeterminate = false;
            Progress.BeginAnimation(
                System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                null);
            Progress.Value = 0;

            SetControlsEnabled(true);
        }
    }

    private void ShowUpdateError(string message, Exception ex)
    {
        StatusText.Text = message;
        StatusText.Foreground = ErrorBrush;
        StatusText.ToolTip = ex.Message;
    }

    private void FromUrlTab_Click(object sender, RoutedEventArgs e) => ShowPage(true);
    private void FromVideoTab_Click(object sender, RoutedEventArgs e) => ShowPage(false);

    private void ShowPage(bool showUrl)
    {
        UrlPage.Visibility = showUrl ? Visibility.Visible : Visibility.Collapsed;
        VideoPage.Visibility = showUrl ? Visibility.Collapsed : Visibility.Visible;
        SlideTabs(showUrl);
        ClearFieldError();
    }

    private void SlideTabs(bool showUrl)
    {
        var duration = TimeSpan.FromMilliseconds(280);

        DoubleAnimation To(double value) => new(value, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };

        // 110 is the width of one button.
        TabPillShift.BeginAnimation(TranslateTransform.XProperty, To(showUrl ? 0 : 110));

        // Dim the inactive button.
        FromUrlTab.BeginAnimation(OpacityProperty, To(showUrl ? 1 : 0.6));
        FromVideoTab.BeginAnimation(OpacityProperty, To(showUrl ? 0.6 : 1));
    }

    // ---------- In-app pop-ups ----------

    private readonly SemaphoreSlim _dialogQueue = new(1, 1);
    private TaskCompletionSource<bool>? _dialogResult;

    // Returns true for the main button, false for the second button or Esc.
    public async Task<bool> ShowDialogAsync(
        string title,
        string message,
        string? details = null,
        string primary = "OK",
        string? secondary = null)
    {
        await _dialogQueue.WaitAsync(); // one pop-up at a time

        try
        {
            _dialogResult = new TaskCompletionSource<bool>();

            DialogTitle.Text = title;
            DialogMessage.Text = message;
            DialogDetails.Text = details?.Trim() ?? "";
            DialogDetails.ScrollToHome();
            DialogDetailsBox.Visibility = string.IsNullOrWhiteSpace(details) ? Visibility.Collapsed : Visibility.Visible;
            DialogPrimary.Content = primary;
            DialogSecondary.Content = secondary;
            DialogSecondary.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;

            DialogLayer.Visibility = Visibility.Visible;
            AnimateDialog();

            _ = Dispatcher.BeginInvoke(
                new Action(() => DialogPrimary.Focus()),
                System.Windows.Threading.DispatcherPriority.Input);

            var result = await _dialogResult.Task;

            DialogLayer.Visibility = Visibility.Collapsed;
            return result;
        }
        finally
        {
            _dialogResult = null;
            _dialogQueue.Release();
        }
    }

    // Quick fade with a slight scale-up.
    private void AnimateDialog()
    {
        DoubleAnimation In(double from) => new(from, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        DialogLayer.BeginAnimation(OpacityProperty, In(0));
        DialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, In(0.94));
        DialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, In(0.94));
    }

    private void DialogPrimary_Click(object sender, RoutedEventArgs e) => _dialogResult?.TrySetResult(true);
    private void DialogSecondary_Click(object sender, RoutedEventArgs e) => _dialogResult?.TrySetResult(false);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _dialogResult is null) return;

        _dialogResult.TrySetResult(false);
        e.Handled = true;
    }

    // The window can still be dragged while a pop-up is open.
    private void DialogLayer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, DialogLayer))
            DragMove();
    }

    // ---------- Inline hints for small mistakes ----------

    private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(229, 72, 77));
    private bool _showingFieldError;

    private void ShowFieldError(Border field, string message)
    {
        ClearFieldError();
        _showingFieldError = true;

        field.BorderBrush = ErrorBrush;
        StatusText.Text = message;
        StatusText.Foreground = ErrorBrush;
    }

    private void ClearFieldError()
    {
        if (!_showingFieldError) return;
        _showingFieldError = false;

        UrlBar.BorderBrush = (Brush)FindResource("Stroke");
        DropZone.BorderBrush = new SolidColorBrush(Color.FromRgb(48, 54, 60));
        StatusText.Text = "Ready";
        StatusText.Foreground = (Brush)FindResource("Accent");
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearFieldError();

        if (UrlPlaceholder is not null)
            UrlPlaceholder.Visibility = string.IsNullOrEmpty(UrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Clipboard.ContainsText()) return;

            UrlBox.Text = Clipboard.GetText().Trim();
            UrlBox.Focus();
            ShowLinkStart();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            StatusText.Text = "Clipboard is busy, try again";
        }
    }

    // Ctrl+V and right-click paste: wait until the text is in, then scroll back.
    private void UrlBox_Pasting(object sender, DataObjectPastingEventArgs e) =>
        Dispatcher.BeginInvoke(
            new Action(ShowLinkStart),
            System.Windows.Threading.DispatcherPriority.Background);

    private void ShowLinkStart()
    {
        UrlBox.CaretIndex = 0;
        UrlBox.ScrollToHome();
    }

    private static readonly object ToolExtractLock = new();
    private static readonly Dictionary<string, string> ExtractedTools = new(StringComparer.OrdinalIgnoreCase);

    private static string? ExtractBundledTool(string exeName)
    {
        lock (ToolExtractLock)
        {
            if (ExtractedTools.TryGetValue(exeName, out var cachedPath) && File.Exists(cachedPath))
                return cachedPath;

            var resourceName = $"ripAudio.Tools.{exeName}";
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (resource is null) return null;

            var toolDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ripAudio", "Tools");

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
        // 1. Prioritize independently updated executables.
        var updatedToolsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ripAudio",
            "UpdatedTools");

        var updatedTool = Path.Combine(updatedToolsDirectory, exeName);

        if (File.Exists(updatedTool))
            return updatedTool;

        // 2. Fall back to the bundled executable.
        var bundled = ExtractBundledTool(exeName);

        if (bundled is not null)
            return bundled;

        // 3. Check beside the application.
        var local = Path.Combine(AppContext.BaseDirectory, exeName);

        if (File.Exists(local))
            return local;

        // 4. Check the application's tools directory.
        var tools = Path.Combine(AppContext.BaseDirectory, "tools", exeName);

        if (File.Exists(tools))
            return tools;

        // 5. Finally, check the system PATH.
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";

        foreach (var dir in path.Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exeName);

                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
            }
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
            await ShowDialogAsync("Download failed", "ripAudio couldn't download this link.", ex.Message);
        }
    }

    private async Task DownloadFromUrlCoreAsync(string format)
    {
        var url = UrlBox.Text.Trim();

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ShowFieldError(UrlBar, "Paste a valid link");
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
                _ = ShowDialogAsync("Deno runtime required",
                    "YouTube support requires the Deno JavaScript runtime. Add deno.exe to ripAudio\\ripAudio\\tools and rebuild. See README.md.");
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

    private async void ConvertMp3_Click(object sender, RoutedEventArgs e) => await ConvertVideoAsync("mp3");
    private async void ConvertWav_Click(object sender, RoutedEventArgs e) => await ConvertVideoAsync("wav");

    private async Task ConvertVideoAsync(string format)
    {
        var input = _videoFile;

        if (input is null)
        {
            ShowFieldError(DropZone, "Choose a video file");
            return;
        }

        var ffmpeg = FindTool("ffmpeg.exe");

        if (ffmpeg is null)
        {
            ShowMissingTools();
            return;
        }

        var extension = format == "mp3" ? ".mp3" : ".wav";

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

        if (dialog.ShowDialog(this) != true) return;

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

        args.Add(dialog.FileName);

        await RunProcessAsync(
            ffmpeg,
            args,
            format == "mp3" ? "Converting video to MP3…" : "Extracting audio to WAV…",
            parseProgress: false);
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
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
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
            await RunChildProcessAsync(executable, args, token, parseProgress);
        });
    }

    private async Task BeginOperationAsync(string status, Func<CancellationToken, Task> operation)
    {
        if (_busy || _updating) return;

        _busy = true;
        _operationCts = new CancellationTokenSource();

        SetControlsEnabled(false);

        StatusText.Text = status;
        StatusText.Foreground = System.Windows.Media.Brushes.LightGreen;

        Progress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
        Progress.Value = 0;
        Progress.IsIndeterminate = status.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase);

        string? error = null;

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
            error = ex.Message;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            _busy = false;

            Progress.IsIndeterminate = false;

            // Return the progress bar to its grey idle state.
            Progress.BeginAnimation(
                System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                null);
            Progress.Value = 0;

            SetControlsEnabled(true);
        }

        if (error is not null)
        {
            var downloading = status.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase);

            await ShowDialogAsync(
                downloading ? "Download failed" : "Conversion failed",
                downloading ? "ripAudio couldn't download this link." : "ripAudio couldn't convert this file.",
                error);
        }
    }

    private async Task<bool> RunChildProcessAsync(
        string executable,
        List<string> args,
        CancellationToken token,
        bool parseProgress)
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
                        StatusText.Text = "Converting…";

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
                message += "\n\nYouTube refused this request (HTTP 403). Confirm Deno and yt-dlp are current. Some videos may additionally require a valid PO Token or authorized account session; ripAudio does not bypass those restrictions.";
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
        var shift = urlGroup ? UrlBitrateShift : VideoBitrateShift;

        var buttons = urlGroup
            ? new[] { Url320Button, Url256Button, Url192Button, Url128Button, Url96Button }
            : new[] { Video320Button, Video256Button, Video192Button, Video128Button, Video96Button };

        var duration = TimeSpan.FromMilliseconds(280);

        DoubleAnimation To(double value) => new(value, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };

        for (var i = 0; i < buttons.Length; i++)
        {
            var isSelected = buttons[i].Tag?.ToString() == selected.ToString();

            // 44 is the width of one button.
            if (isSelected)
                shift.BeginAnimation(TranslateTransform.XProperty, To(i * 44));

            // Dim the unselected buttons.
            buttons[i].BeginAnimation(OpacityProperty, To(isSelected ? 1 : 0.6));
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

        // Fade the whole group while a download or conversion is running.
        UrlBitrateStrip.Opacity = VideoBitrateStrip.Opacity = enabled ? 1 : 0.42;
    }

    private void SetControlsEnabled(bool enabled)
    {
        UpdateActionButton.IsEnabled =
            enabled && !_checkingForUpdates && !_updating;

        UrlBox.IsEnabled = enabled;
        PasteButton.IsEnabled = enabled;
        DownloadMp3Button.IsEnabled = enabled;
        DownloadWavButton.IsEnabled = enabled;
        ConvertMp3Button.IsEnabled = enabled;
        ConvertWavButton.IsEnabled = enabled;

        SetBitrateButtonsEnabled(enabled);
        DropZone.IsEnabled = enabled;
    }

    private void ShowMissingTools()
    {
        _ = ShowDialogAsync(
            "Required tools not found",
            "This build does not contain the media tools. Add yt-dlp.exe and ffmpeg.exe to the project tools folder and rebuild, or place them beside ripAudio.exe / on PATH. See README.md for setup instructions.");
    }

    private void SelectFile(IEnumerable<string> paths)
    {
        if (_busy || _dialogResult is not null) return;

        var file = paths.FirstOrDefault(p =>
            File.Exists(p) && !p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

        if (file is null) return;

        ClearFieldError();
        _videoFile = file;
        ClearFileButton.Visibility = Visibility.Visible;
        DropLabel.Text = Path.GetFileName(file);
    }

    private void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a video file",
            Multiselect = false,
            Filter = "Video and media files|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv;*.mpeg;*.mpg;*.ts;*.m2ts;*.3gp;*.ogv*"
        };

        if (dialog.ShowDialog() == true)
            SelectFile([dialog.FileName]);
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
            SelectFile(files);
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            SelectFile(files);
    }

    private void ClearFile_Click(object sender, RoutedEventArgs e)
    {
        _videoFile = null;
        ClearFileButton.Visibility = Visibility.Collapsed;
        DropLabel.Text = "Drop a video file here or click to browse";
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
            // Use the default Music\ripAudio folder if settings are missing or unreadable.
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
            _ = ShowDialogAsync(
                "Settings not saved",
                "The output folder was changed but the preference could not be saved.",
                ex.Message);
        }
    }

    private void ChooseOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose ripAudio output folder",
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
}
