using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Caffeinated.Data;
using Caffeinated.Data.Updates;
using Caffeinated.Drivers;

namespace Caffeinated.App;

/// <summary>
/// Help → Check for updates (design-plan §14, amended 2026-09-15). Checks GitHub releases.
/// On the operator's click, it downloads the portable zip, verifies its SHA-256 and unpacks it as
/// a new versioned folder beside this one. Never silent, never in place, never during a run —
/// and the change to the new version stays a human act.
/// </summary>
public sealed class UpdateViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private readonly UpdateSettings _settings;
    private readonly Lazy<UpdateChecker> _checker;
    private CancellationTokenSource? _cts;

    public UpdateViewModel(MainViewModel owner)
    {
        _owner = owner;
        _settings = UpdateSettings.LoadOrDefault(owner.Data.Root);
        _checker = new Lazy<UpdateChecker>(() => new UpdateChecker(UpdateChecker.CreateHttpClient(owner.SoftwareVersion)));

        CheckCommand = new RelayCommand(async () => await CheckAsync(), () => !IsBusy);
        InstallCommand = new RelayCommand(async () => await InstallAsync(), () => !IsBusy && Available is not null && Installed is null);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        OpenReleasePageCommand = new RelayCommand(() => Open(Available!.PageUrl), () => Available is not null);
        SkipCommand = new RelayCommand(SkipThisVersion, () => Available is not null && !IsBusy);
        LaunchCommand = new RelayCommand(LaunchInstalled, () => Installed is not null);
        OpenFolderCommand = new RelayCommand(() => Open(Installed!.Folder), () => Installed is not null);
    }

    public RelayCommand CheckCommand { get; }
    public RelayCommand InstallCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand OpenReleasePageCommand { get; }
    public RelayCommand SkipCommand { get; }
    public RelayCommand LaunchCommand { get; }
    public RelayCommand OpenFolderCommand { get; }

    public string CurrentVersionText => $"This version: {_owner.SoftwareVersion}";
    public string SourceText => $"Release source: github.com/{_settings.Repository}";

    private string _status = "Click Check now to do a check for a newer release on GitHub.";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set { Set(ref _isBusy, value); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private bool _showProgress;
    public bool ShowProgress { get => _showProgress; private set => Set(ref _showProgress, value); }

    private ReleaseInfo? _available;
    public ReleaseInfo? Available
    {
        get => _available;
        private set { Set(ref _available, value); Raise(nameof(NotesTitle)); Raise(nameof(NotesText)); Raise(nameof(HasRelease)); }
    }

    public bool HasRelease => Available is not null;
    public string NotesTitle => Available is null ? "Release notes" : $"Release notes — {Available.Title}";
    public string NotesText => Available is null ? ""
        : (Available.PublishedAt is { } when ? $"Published {when.LocalDateTime:yyyy-MM-dd}" : "") +
          (Available.PortableZip is { Size: > 0 } z ? $" · download {Mb(z.Size)}" : "") +
          (Available.IsPrerelease ? " · PRE-RELEASE" : "") +
          Environment.NewLine + Environment.NewLine +
          (string.IsNullOrWhiteSpace(Available.Notes) ? "(no notes published)" : Available.Notes);

    private InstallResult? _installed;
    public InstallResult? Installed
    {
        get => _installed;
        private set { Set(ref _installed, value); Raise(nameof(HasInstalled)); Raise(nameof(InstalledText)); }
    }

    public bool HasInstalled => Installed is not null;
    public string InstalledText => Installed is null ? ""
        : $"The new version is installed adjacent to this version:{Environment.NewLine}{Installed.Folder}{Environment.NewLine}{Environment.NewLine}" +
          "Before you use it on the bench, run caffeinated-selftest.exe in that folder (read-only check). This version stays " +
          "installed and does not change. You can go back to it (rollback).";

    /// <summary>Status-bar notice from the startup check; null if there is nothing to say.</summary>
    private string? _banner;
    public string? Banner { get => _banner; private set { Set(ref _banner, value); Raise(nameof(HasBanner)); } }
    public bool HasBanner => Banner is not null;

    public bool CheckAtStartup
    {
        get => _settings.CheckAtStartup;
        set { _settings.CheckAtStartup = value; SaveSettings(); Raise(); }
    }

    /// <summary>Opt-in startup check: quiet on success, silent if offline (an air-gapped bench is normal).</summary>
    public async Task StartupCheckAsync()
    {
        if (!_settings.CheckAtStartup) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await RunCheckAsync(cts.Token);
            if (result.Available is { } rel && rel.Version.ToString() != _settings.SkippedVersion)
                Banner = $"⬆ Caffeinated EMC {rel.Version} available";
        }
        catch (Exception ex)
        {
            TransportTrace.Current?.Mark("update.check", $"startup check skipped: {ex.Message}");
        }
    }

    private async Task CheckAsync()
    {
        IsBusy = true;
        Status = $"The check of github.com/{_settings.Repository} is in progress…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var result = await RunCheckAsync(cts.Token);
            Status = result.Message;
            Banner = result.UpdateAvailable ? $"⬆ Caffeinated EMC {result.Available!.Version} available" : null;
        }
        catch (OperationCanceledException) { Status = "GitHub did not answer in time. Caffeinated EMC operates correctly without updates."; }
        catch (UpdateException ex) { Status = ex.Message; }
        catch (Exception ex) { Status = $"The update check failed: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    private async Task<UpdateCheckResult> RunCheckAsync(CancellationToken ct)
    {
        if (!ReleaseVersion.TryParse(_owner.SoftwareVersion, out var current))
            throw new UpdateException($"The version of this build ('{_owner.SoftwareVersion}') is not a release version. Thus the program cannot compare it.");

        var result = await _checker.Value.CheckAsync(_settings.Repository, current, ct);
        Available = result.Available;
        _settings.LastCheckedUtc = DateTimeOffset.UtcNow;
        SaveSettings();
        TransportTrace.Current?.Mark("update.check", result.Message);
        return result;
    }

    private async Task InstallAsync()
    {
        if (Available is not { } release) return;
        if (_owner.BusBusy)
        {
            Status = "A run or calibration is in progress. Install the update after it is complete.";
            return;
        }

        var appDir = AppContext.BaseDirectory;
        string target;
        try { target = SideBySideInstaller.TargetFolderFor(appDir, release.Version); }
        catch (UpdateException ex) { Status = ex.Message; return; }

        // CAFFEINATED_DATA or the per-user fallback: the new version finds the same folder, so the program copies nothing
        var sharedData = _owner.Data.Origin != DataOrigin.BesideApp;
        var carry = sharedData ? null : _owner.Data.Root;
        var dataBytes = await Task.Run(() => SideBySideInstaller.DataSize(carry));

        var dataLine = sharedData
            ? $"Your data folder ({_owner.Data.Root}) is not in the folder of this version. The new version uses it as it is."
            : $"The program will COPY your CaffeinatedData ({Mb(dataBytes)}) into the new version. The original stays here. Thus you can " +
              "go back to this version (rollback). This version will not show the sessions that you record in the new version. " +
              "To use one data folder for all versions, set CAFFEINATED_DATA.";

        if (Dialogs.Show(
                $"Download Caffeinated EMC {release.Version} ({Mb(release.PortableZip!.Size)}) from GitHub and unpack it adjacent to this version? " +
                $"This version ({_owner.SoftwareVersion}) does not change." + Dialogs.More +
                $"The program verifies the SHA-256 of the download. Then it unpacks the new version as:{Environment.NewLine}{target}" +
                $"{Environment.NewLine}{Environment.NewLine}{dataLine}",
                "Caffeinated EMC — Install update side-by-side", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        ShowProgress = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        try
        {
            Status = $"The download of CaffeinatedEMC-{release.Version}.zip is in progress…";
            var downloads = Path.Combine(Path.GetTempPath(), "CaffeinatedEMC-updates");
            var zip = await _checker.Value.DownloadVerifiedAsync(release, downloads,
                new Progress<double>(p => Progress = p), _cts.Token);

            Status = "The download is verified. The program now unpacks it adjacent to this version…";
            var result = await Task.Run(() => SideBySideInstaller.Install(zip, appDir, release.Version, carry));
            try { File.Delete(zip); } catch { /* a temporary file — it does no harm if it stays */ }

            Installed = result;
            Status = $"Caffeinated EMC {release.Version} is installed" + (result.DataCopied ? $" (the program copied CaffeinatedData, {Mb(result.DataBytes)})." : ".");
            TransportTrace.Current?.Mark("update.installed", $"{release.Version} -> {result.Folder}");
            Banner = null;
        }
        catch (OperationCanceledException) { Status = "The download was cancelled. The program installed nothing."; }
        catch (UpdateException ex) { Status = ex.Message; }
        catch (Exception ex) { Status = $"The installation failed: {ex.Message}"; }
        finally
        {
            IsBusy = false;
            ShowProgress = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private void SkipThisVersion()
    {
        _settings.SkippedVersion = Available!.Version.ToString();
        SaveSettings();
        Banner = null;
        Status = $"The startup check will not tell you about {Available.Version}. Check now still shows it.";
    }

    private void LaunchInstalled()
    {
        if (Installed is null) return;
        if (_owner.BusBusy)
        {
            Status = "A run or calibration is in progress. Start the new version after it is complete.";
            return;
        }
        // the new version waits until this process releases the data folder (R-7) — it can share it through CAFFEINATED_DATA.
        // This window closes only after the new version starts: if the start fails, Caffeinated EMC stays open (A-3)
        if (!Shell.Open(Installed.ExePath, "the new version", $"{App.AfterPidArgument} {Environment.ProcessId}", Installed.Folder))
        {
            Status = "The new version did not start. This version stays open. The message gives the cause.";
            return;
        }
        Application.Current.MainWindow?.Close();
    }

    private void SaveSettings()
    {
        try { JsonStore.Save(UpdateSettings.PathIn(_owner.Data.Root), _settings); }
        catch { /* a preference that the app cannot save must never break the app */ }
    }

    private static void Open(string target) => Shell.Open(target, "the release page");

    private static string Mb(long bytes) => bytes < 1024 * 1024 ? $"{bytes / 1024.0:F0} KB" : $"{bytes / (1024.0 * 1024.0):F0} MB";
}
