using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Velopack;
using Velopack.Sources;
using System.Windows.Threading;
using System.Windows.Media;

namespace AudioDrop;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<QueueItem> items = [];
    private readonly string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Souti", "settings.json");
    private CancellationTokenSource? cancellation;
    private bool running;
    private bool updating;
    private readonly CancellationTokenSource lifetime = new();
    private DateTimeOffset lastUpdateCheck;
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private string? downloader, ffmpeg, deno;

    public MainWindow()
    {
        InitializeComponent();
        QueueList.ItemsSource = items;
        OutputFolder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Souti");
        try
        {
            var previousSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioDrop", "settings.json");
            var loadPath = File.Exists(settingsPath) ? settingsPath : previousSettings;
            if (File.Exists(loadPath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(loadPath));
                if (settings is not null && !string.IsNullOrWhiteSpace(settings.OutputFolder))
                {
                    OutputFolder.Text = MigrateOutputFolder(settings.OutputFolder);
                    if (!string.Equals(OutputFolder.Text, settings.OutputFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (Directory.Exists(settings.OutputFolder) && !Directory.Exists(OutputFolder.Text))
                                Directory.Move(settings.OutputFolder, OutputFolder.Text);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // Keep the new default even if an old file is locked or the destination already exists.
                        }
                    }
                    Quality.SelectedIndex = Math.Clamp(settings.QualityIndex, 0, 2);
                    AutoUpdates.IsChecked = settings.AutoUpdate;
                    lastUpdateCheck = settings.LastUpdateCheck;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        SaveSettings();
        Activated += (_, _) => { if (!running) RefreshTools(); };
        RefreshTools();
        Loaded += async (_, _) => await CheckUpdatesAsync(false);
        updateTimer.Tick += async (_, _) => await CheckUpdatesAsync(false);
        updateTimer.Start();
        Closed += (_, _) => { updateTimer.Stop(); lifetime.Cancel(); };
    }

    private void RefreshTools()
    {
        downloader = FindTool("yt-dlp.exe");
        ffmpeg = FindTool("ffmpeg.exe");
        deno = FindTool("deno.exe");
        var missing = new List<string>();
        if (downloader is null) missing.Add("yt-dlp");
        if (ffmpeg is null || FindTool("ffprobe.exe") is null) missing.Add("FFmpeg / ffprobe");
        if (deno is null) missing.Add("Deno");
        ToolStatus.Text = missing.Count == 0 ? "Outils prêts  /  Audio MP3" : $"Outils manquants : {string.Join(", ", missing)}. Cliquez sur Vérifier.";
        if (!running) Summary.Text = items.Count == 0 ? "Votre file est vide" : $"{items.Count} lien(s) dans la file";
        StartButton.IsEnabled = !running && missing.Count == 0 && items.Any(i => i.State is JobState.Queued or JobState.Failed or JobState.Cancelled);
    }

    private static string? FindTool(string name)
    {
        // Prefer portable tools over machine-wide installations.
        var directories = new[] { ToolUpdater.ActiveDirectory ?? "", Path.Combine(AppContext.BaseDirectory, "tools"), AppContext.BaseDirectory }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        return directories.Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.Combine(d.Trim().Trim('"'), name)).FirstOrDefault(File.Exists);
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try { if (Clipboard.ContainsText()) UrlInput.Text = Clipboard.GetText(); }
        catch (System.Runtime.InteropServices.COMException) { InputHint.Text = "Le presse-papiers est occupé. Réessayez."; }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        int added = 0, skipped = 0;
        foreach (var raw in UrlInput.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var url = NormalizeVideoUrl(raw);
            if (url is null || items.Any(i => i.Url == url)) { skipped++; continue; }
            var item = new QueueItem { Url = url, Title = url };
            items.Add(item);
            _ = LoadThumbnailAsync(item);
            added++;
        }
        if (added > 0) UrlInput.Clear();
        InputHint.Text = $"{added} ajouté(s)" + (skipped > 0 ? $" / {skipped} lien(s) invalide(s) ou en double ignoré(s)." : ".");
        EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTools();
    }

    internal static string? NormalizeVideoUrl(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        string? id = null;
        var host = uri.Host.ToLowerInvariant();
        if (host == "youtu.be") id = uri.AbsolutePath.Trim('/');
        else if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com")
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length == 2 && segments[0] is "shorts" or "live" or "embed") id = segments[1];
            else if (uri.AbsolutePath == "/watch")
                id = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
                    .FirstOrDefault(p => p.Length == 2 && p[0] == "v")?.ElementAt(1);
        }
        return id is not null && Regex.IsMatch(id, @"^[A-Za-z0-9_-]{11}$") ? $"https://www.youtube.com/watch?v={id}" : null;
    }

    internal static string MigrateOutputFolder(string folder)
    {
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        var currentDefault = Path.Combine(music, "Souti");
        if (string.IsNullOrWhiteSpace(folder)) return currentDefault;
        try
        {
            var previousDefault = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(music, "AudioDrop")));
            var configured = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            return configured.Equals(previousDefault, StringComparison.OrdinalIgnoreCase) ? currentDefault : folder;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return folder; }
    }

    private async Task LoadThumbnailAsync(QueueItem item)
    {
        try { item.Thumbnail = await ThumbnailLoader.LoadAsync(item.Url, lifetime.Token); }
        catch (OperationCanceledException) { }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choisir le dossier de vos MP3" };
        if (Directory.Exists(OutputFolder.Text)) dialog.InitialDirectory = OutputFolder.Text;
        if (dialog.ShowDialog() == true) { OutputFolder.Text = dialog.FolderName; SaveSettings(); }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(OutputFolder.Text);
            Process.Start(new ProcessStartInfo(OutputFolder.Text) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Impossible d’ouvrir le dossier"); }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in items.Where(i => i.State is JobState.Completed or JobState.Failed or JobState.Cancelled).ToList()) items.Remove(item);
        EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTools();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        RefreshTools();
        if (!StartButton.IsEnabled) return;
        try { Directory.CreateDirectory(OutputFolder.Text); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Impossible d’enregistrer dans ce dossier"); return; }
        SaveSettings();
        var batch = items.Where(i => i.State != JobState.Completed).ToList();
        var destination = OutputFolder.Text;
        var bitrate = ((ComboBoxItem)Quality.SelectedItem).Tag.ToString()!;
        cancellation = new CancellationTokenSource();
        SetRunning(true);
        int completed = 0, failed = 0;
        try
        {
            foreach (var item in batch)
            {
                if (cancellation.IsCancellationRequested) break;
                Summary.Text = $"Conversion {completed + failed + 1} sur {batch.Count}";
                QueueList.ScrollIntoView(item);
                try { await ConvertAsync(item, destination, bitrate, cancellation.Token); completed++; }
                catch (OperationCanceledException) { item.SetState(JobState.Cancelled, "Annulé. Vous pouvez réessayer."); break; }
                catch (Exception ex) { item.SetState(JobState.Failed, FriendlyError(ex.Message)); item.Details = ex.Message; failed++; }
            }
            Summary.Text = $"{(cancellation.IsCancellationRequested ? "Arrêté" : "Lot terminé")} / {completed} enregistré(s) / {failed} échec(s)";
        }
        finally
        {
            cancellation.Dispose();
            cancellation = null;
            SetRunning(false);
        }
    }

    private async Task ConvertAsync(QueueItem item, string destination, string bitrate, CancellationToken token)
    {
        item.Progress = 0;
        item.Details = null;
        item.SetState(JobState.Running, "Connexion à YouTube...");
        var start = new ProcessStartInfo(downloader!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        // ArgumentList preserves paths and URLs without shell quoting.
        string[] args = ["--ignore-config", "--no-playlist", "--no-colors", "--newline", "--progress", "--encoding", "utf-8",
            "--no-simulate", "--windows-filenames", "--no-overwrites", "--socket-timeout", "30", "--match-filters", "!is_live",
            "--js-runtimes", $"deno:{deno}", "--ffmpeg-location", Path.GetDirectoryName(ffmpeg!)!,
            "-f", "bestaudio/best", "--extract-audio", "--audio-format", "mp3", "--audio-quality", bitrate,
            "--embed-metadata", "--print", "before_dl:TITLE:%(title)s", "--print", "after_move:FILE:%(filepath)s",
            "--progress-template", "download:PROGRESS:%(progress._percent_str)s",
            "-o", Path.Combine(destination, "%(title).160B [%(id)s].%(ext)s"), "--", item.Url];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        process.Start();
        // Cancellation must stop the encoder subprocess as well as the downloader.
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var errors = new List<string>();
        string? savedFile = null;
        async Task ReadAsync(StreamReader reader, bool isError)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("TITLE:")) item.Title = line[6..];
                else if (line.StartsWith("FILE:")) savedFile = line[5..];
                else if (line.StartsWith("PROGRESS:"))
                {
                    if (double.TryParse(line[9..].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                    {
                        item.Progress = Math.Clamp(percent, 0, 100);
                        item.IsIndeterminate = false;
                        item.Label = $"{percent:0}%";
                        item.Status = "Téléchargement de l’audio...";
                    }
                }
                else if (line.Contains("[ExtractAudio]"))
                {
                    item.Status = "Encodage du MP3...";
                    item.Label = "Encodage";
                    item.IsIndeterminate = true;
                }
                else if (isError && !string.IsNullOrWhiteSpace(line))
                {
                    errors.Add(line);
                    if (errors.Count > 30) errors.RemoveAt(0);
                }
            }
        }
        await Task.WhenAll(ReadAsync(process.StandardOutput, false), ReadAsync(process.StandardError, true), process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new IOException(errors.LastOrDefault(l => l.StartsWith("ERROR:")) ?? errors.LastOrDefault() ?? "La conversion a échoué. Mettez les outils à jour et réessayez.");
        if (string.IsNullOrWhiteSpace(savedFile) || !File.Exists(savedFile))
            throw new IOException("Aucun fichier produit. La vidéo peut être en direct ou indisponible.");
        item.Progress = 100;
        item.SetState(JobState.Completed, $"Enregistré : {Path.GetFileName(savedFile)}");
    }

    private void SetRunning(bool value)
    {
        running = value;
        StartButton.IsEnabled = !value && items.Any(i => i.State != JobState.Completed);
        AddButton.IsEnabled = BrowseButton.IsEnabled = Quality.IsEnabled = ClearButton.IsEnabled = !value;
        CancelButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = true;
        UpdateButton.IsEnabled = !value && !updating;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        Summary.Text = "Arrêt en cours...";
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, JsonSerializer.Serialize(new AppSettings(OutputFolder.Text, Quality.SelectedIndex, AutoUpdates.IsChecked == true, lastUpdateCheck)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ToolStatus.Text = "Impossible de mémoriser vos préférences. La session reste utilisable."; }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (running)
        {
            e.Cancel = true;
            MessageBox.Show(this, "Annulez le lot en cours avant de fermer Souti.", "Conversion en cours");
            return;
        }
        SaveSettings();
    }

    private static string FriendlyError(string message)
    {
        if (message.Contains("not a bot", StringComparison.OrdinalIgnoreCase) || message.Contains("sign in", StringComparison.OrdinalIgnoreCase))
            return "YouTube demande une connexion ou une vérification. Essayez plus tard ou avec une autre vidéo.";
        if (message.Contains("private", StringComparison.OrdinalIgnoreCase)) return "Cette vidéo est privée.";
        if (message.Contains("unavailable", StringComparison.OrdinalIgnoreCase) || message.Contains("not available", StringComparison.OrdinalIgnoreCase))
            return "Cette vidéo est indisponible ou soumise à une restriction.";
        if (message.Contains("timed out", StringComparison.OrdinalIgnoreCase) || message.Contains("network", StringComparison.OrdinalIgnoreCase))
            return "La connexion a échoué. Vérifiez votre accès Internet et réessayez.";
        return "La conversion a échoué. Survolez ce message pour voir le détail technique.";
    }

    private void AutoUpdates_Click(object sender, RoutedEventArgs e)
    {
        SaveSettings();
        if (AutoUpdates.IsChecked != true) UpdateStatus.Text = "Vérifications automatiques désactivées. Le bouton Vérifier reste disponible.";
    }

    private async void Update_Click(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(true);

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (running || updating) return;
        if (!manual && (AutoUpdates.IsChecked != true || DateTimeOffset.UtcNow - lastUpdateCheck < TimeSpan.FromHours(24)))
        {
            UpdateStatus.Text = AutoUpdates.IsChecked == true ? "Vérification automatique toutes les 24 h." : "Vérifications automatiques désactivées.";
            return;
        }
        updating = true;
        UpdateStatus.ToolTip = null;
        UpdateButton.IsEnabled = false;
        RefreshTools();
        string toolsResult;
        // Check the application independently of the larger media-tool downloads.
        var appUpdate = CheckAppSafelyAsync();
        try
        {
            toolsResult = await new ToolUpdater().UpdateAsync(new Progress<string>(s => UpdateStatus.Text = s), lifetime.Token);
        }
        catch (OperationCanceledException) { updating = false; return; }
        catch (Exception ex)
        {
            toolsResult = "Outils conservés. Mise à jour indisponible (connexion ou serveur).";
            UpdateStatus.ToolTip = ex.Message;
        }
        try
        {
            var appResult = await appUpdate;
            UpdateStatus.Text = toolsResult + " " + appResult;
            lastUpdateCheck = DateTimeOffset.UtcNow;
            SaveSettings();
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = toolsResult + " Vérification de Souti indisponible. Réessayez plus tard.";
            UpdateStatus.ToolTip = ex.Message;
        }
        finally
        {
            updating = false;
            UpdateButton.IsEnabled = !running;
            RefreshTools();
        }
    }

    private async Task<string> CheckAppSafelyAsync()
    {
        try { return await CheckAppUpdateAsync(); }
        catch (OperationCanceledException) { return "Vérification annulée."; }
        catch (Exception ex)
        {
            UpdateStatus.ToolTip = ex.Message;
            return "Vérification de Souti indisponible. Réessayez plus tard.";
        }
    }

    private async Task<string> CheckAppUpdateAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "update-settings.json");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path, lifetime.Token));
        var repo = json.RootElement.GetProperty("GitHubRepository").GetString();
        if (!Uri.TryCreate(repo, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com" || uri.AbsolutePath.Trim('/').Split('/').Length != 2)
            throw new IOException("Le dépôt de mise à jour est invalide.");
        var manager = new UpdateManager(new GithubSource(repo!, null, false));
        if (!manager.IsInstalled) return "Pour mettre Souti à jour automatiquement, utilisez la version Setup.";
        if (manager.UpdatePendingRestart is not null) return "Nouvelle version prête pour le prochain lancement.";
        var update = await manager.CheckForUpdatesAsync();
        if (update is null) return "Souti est à jour.";
        await manager.DownloadUpdatesAsync(update, p => Dispatcher.InvokeAsync(() => UpdateStatus.Text = $"Téléchargement de Souti : {p} %"), lifetime.Token);
        return "Nouvelle version téléchargée. Elle sera appliquée au prochain lancement.";
    }
}

public record AppSettings(string OutputFolder, int QualityIndex, bool AutoUpdate = true, DateTimeOffset LastUpdateCheck = default);
public enum JobState { Queued, Running, Completed, Failed, Cancelled }

public sealed class QueueItem : INotifyPropertyChanged
{
    public string Url { get; init; } = "";
    private string title = "", status = "Prêt pour la conversion", label = "En attente";
    private double progress;
    private bool indeterminate;
    private string? details;
    private ImageSource? thumbnail;
    public ImageSource? Thumbnail { get => thumbnail; set { thumbnail = value; Notify(nameof(Thumbnail)); } }
    public string? Details { get => details; set { details = value; Notify(nameof(Details)); } }
    public JobState State { get; private set; }
    public string Title { get => title; set { title = value; Notify(nameof(Title)); } }
    public string Status { get => status; set { status = value; Notify(nameof(Status)); } }
    public string Label { get => label; set { label = value; Notify(nameof(Label)); } }
    public double Progress { get => progress; set { progress = value; Notify(nameof(Progress)); } }
    public bool IsIndeterminate { get => indeterminate; set { indeterminate = value; Notify(nameof(IsIndeterminate)); } }
    public void SetState(JobState state, string message)
    {
        State = state;
        Status = message;
        IsIndeterminate = state == JobState.Running;
        Label = state switch { JobState.Completed => "Enregistré", JobState.Failed => "Échec", JobState.Cancelled => "Annulé", JobState.Running => "Connexion", _ => "En attente" };
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
