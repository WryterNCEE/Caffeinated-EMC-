using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Video;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;

namespace Caffeinated.App;

/// <summary>One ROI in the Rehearse tab: its config and live readings.</summary>
public sealed class RoiCardViewModel : ObservableObject
{
    private readonly RehearseViewModel _owner;
    public RoiConfig Config { get; }

    public static IReadOnlyList<RoiType> TypeOptions { get; } = Enum.GetValues<RoiType>();
    public static IReadOnlyList<MotionExpect> ExpectOptions { get; } = Enum.GetValues<MotionExpect>();

    public RoiCardViewModel(RoiConfig config, RehearseViewModel owner)
    {
        Config = config;
        _owner = owner;
        RemoveCommand = new RelayCommand(() => _owner.RemoveRoi(this));
    }

    public RelayCommand RemoveCommand { get; }

    public string Name { get => Config.Name; set { Config.Name = value; Raise(); _owner.ConfigChanged(); } }
    public RoiType Type
    {
        get => Config.Type;
        set { Config.Type = value; Raise(); Raise(nameof(IsMotion)); _owner.ConfigChanged(); }
    }
    public MotionExpect MotionExpect
    {
        get => Config.MotionExpect;
        set { Config.MotionExpect = value; Raise(); _owner.ConfigChanged(); }
    }
    public bool FailOnChange
    {
        get => Config.FailOnChange;
        set { Config.FailOnChange = value; Raise(); _owner.ConfigChanged(); }
    }
    public bool IsMotion => Type == RoiType.Motion;

    // live readings (rehearse loop, UI thread)
    private string _liveText = "—";
    public string LiveText { get => _liveText; set => Set(ref _liveText, value); }
    private string _verdictText = "idle";
    public string VerdictText { get => _verdictText; set => Set(ref _verdictText, value); }
}

/// <summary>
/// Rehearse mode (§10.6.7): a live camera preview, ROIs that the operator draws, and detectors
/// that learn and judge in real time — the rehearsal before a monitored run.
/// The program saves the ROI layout to CaffeinatedData/video.rois.json, and live runs use that layout.
/// </summary>
public sealed class RehearseViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private volatile bool _detectorsDirty;

    /// <summary>
    /// The capture of one preview (A-6). It has its own stop flag: before, after a Stop and then a Start,
    /// the exit of the old worker stopped the new worker. It also has its worker, which opens the camera,
    /// reads it and releases it.
    /// </summary>
    private sealed class Capture
    {
        public volatile bool Running = true;
        public Thread? Worker;
        public volatile DemoSource? Demo;
        public readonly ManualResetEventSlim Released = new(false);
    }
    private Capture? _capture;

    /// <summary>
    /// A snapshot for the worker that the UI thread maintains. The worker must NEVER
    /// call Dispatcher.Invoke synchronously: Stop() joins it from the UI thread
    /// (window close), and those two together are a deadlock.
    /// </summary>
    private volatile List<RoiCardViewModel> _cardSnapshot = new();

    public ObservableCollection<RoiCardViewModel> Rois { get; } = new();

    /// <summary>"demo" and the cameras on this PC by name (A-6); a stored choice that is not connected now stays in the list.</summary>
    public ObservableCollection<string> CameraOptions { get; } = new() { CameraCatalog.Demo };
    public RelayCommand RefreshCamerasCommand { get; }

    private string _camera = CameraCatalog.Demo;
    public string Camera
    {
        get => _camera;
        set { if (value is null || !Set(ref _camera, value)) return; Raise(nameof(CameraNote)); ConfigChanged(); }
    }

    private IReadOnlyList<CameraInfo> _cameras = Array.Empty<CameraInfo>();
    /// <summary>What the selected camera is on this PC now: an index from an older layout, or a camera that is not connected.</summary>
    public string CameraNote
    {
        get
        {
            var choice = CameraCatalog.Resolve(Camera, _cameras);
            if (choice.IsDemo) return "";
            if (choice.Problem is { } p) return p;
            return int.TryParse(Camera, out _) ? $"This camera is selected by number ({choice.Name} is at that number now). Select it by name. Then a camera that you connect again stays the same camera." : "";
        }
    }

    /// <summary>Lists the cameras on a thread that is not the UI thread (DirectShow can be slow) and keeps the selection.</summary>
    public async Task RefreshCamerasAsync()
    {
        var cameras = await Task.Run(CameraCatalog.List);
        _cameras = cameras;
        var keep = Camera;
        var wanted = new List<string> { CameraCatalog.Demo };
        wanted.AddRange(cameras.Select(c => c.Name));
        if (!wanted.Contains(keep, StringComparer.OrdinalIgnoreCase)) wanted.Add(keep);
        // in place: the box keeps its selection if its list is not reset
        for (var i = CameraOptions.Count - 1; i >= 0; i--)
            if (!wanted.Contains(CameraOptions[i], StringComparer.OrdinalIgnoreCase) && !CameraOptions[i].Equals(keep, StringComparison.OrdinalIgnoreCase))
                CameraOptions.RemoveAt(i);
        foreach (var w in wanted)
            if (!CameraOptions.Contains(w, StringComparer.OrdinalIgnoreCase)) CameraOptions.Add(w);
        Raise(nameof(CameraNote));
        if (!IsRunning)
            Status = cameras.Count == 0 ? "The program found no camera on this PC. 'demo' shows the synthetic bench." : $"The program found {cameras.Count} camera(s).";
    }

    private RoiType _nextRoiType = RoiType.LedState;
    public RoiType NextRoiType { get => _nextRoiType; set => Set(ref _nextRoiType, value); }
    public static IReadOnlyList<RoiType> TypeOptions { get; } = Enum.GetValues<RoiType>();

    private BitmapSource? _preview;
    public BitmapSource? Preview { get => _preview; private set => Set(ref _preview, value); }

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }

    private string _status = "Select a camera (or 'demo') and click Start. Then drag on the preview to add ROIs.";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _demoHealthy = true;
    public string DemoToggleText => _demoHealthy ? "Simulate failure" : "Restore EUT";
    public string DemoToggleGlyph => _demoHealthy ? "Warn" : "Check";

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand DemoToggleCommand { get; }

    private bool _loading;

    public RehearseViewModel(MainViewModel owner)
    {
        _owner = owner;
        StartCommand = new RelayCommand(Start, () => !IsRunning);
        StopCommand = new RelayCommand(Stop, () => IsRunning);
        DemoToggleCommand = new RelayCommand(ToggleDemo, () => IsRunning && _capture?.Demo is not null);
        RefreshCamerasCommand = new RelayCommand(async () => await RefreshCamerasAsync(), () => !IsRunning);
        Load();
        if (!CameraOptions.Contains(_camera, StringComparer.OrdinalIgnoreCase)) CameraOptions.Add(_camera);
    }

    private string ConfigPath => Path.Combine(_owner.Data.Root, "video.rois.json");

    private void Load()
    {
        _loading = true;
        try
        {
            if (File.Exists(ConfigPath))
            {
                var file = JsonStore.Load<VideoRoiFile>(ConfigPath);
                _camera = file.Camera;
                foreach (var r in file.Rois) Rois.Add(new RoiCardViewModel(r, this));
            }
        }
        catch { /* a broken layout never blocks the tab */ }
        finally { _loading = false; }
    }

    public void ConfigChanged()
    {
        if (_loading) return;
        var file = new VideoRoiFile { Camera = Camera };
        file.Rois.AddRange(Rois.Select(r => r.Config));
        // the regions that decide EUT verdicts are test configuration: the program records them in a log (roadmap R-2)
        _owner.Audit.Write(ConfigPath, "video-layout", "video.rois.json", () => JsonStore.Save(ConfigPath, file), $"{file.Rois.Count} region(s)");
        _cardSnapshot = Rois.ToList(); // UI thread — the worker reads this, never Rois
        _detectorsDirty = true;
    }

    public void AddRoi(double x, double y, double w, double h)
    {
        var config = new RoiConfig
        {
            Name = $"{NextRoiType} {Rois.Count(r => r.Type == NextRoiType) + 1}",
            Type = NextRoiType,
            X = x, Y = y, W = w, H = h
        };
        Rois.Add(new RoiCardViewModel(config, this));
        ConfigChanged();
    }

    public void RemoveRoi(RoiCardViewModel card)
    {
        Rois.Remove(card);
        ConfigChanged();
    }

    private void ToggleDemo()
    {
        if (_capture?.Demo is not { } demo) return;
        _demoHealthy = !_demoHealthy;
        demo.Healthy = _demoHealthy;
        Raise(nameof(DemoToggleText)); Raise(nameof(DemoToggleGlyph)); Raise(nameof(DemoToggleGlyph));
    }

    private void Start()
    {
        // the worker of the last preview still holds the camera (a stuck DirectShow read): a second open would fail
        if (_capture is { Worker.IsAlive: true })
        {
            Status = "The camera of the last preview is not closed yet. Wait a moment, then click Start again.";
            return;
        }
        IsRunning = true;
        _cardSnapshot = Rois.ToList();
        _detectorsDirty = true;
        Status = "The rehearsal is in progress. The detectors learn for a few seconds, then they judge live.";
        var capture = new Capture();
        capture.Worker = new Thread(() => RehearseLoop(capture, Camera)) { IsBackground = true, Name = "caffeinated-rehearse" };
        _capture = capture;
        capture.Worker.Start();
    }

    /// <summary>Stops the preview. Its worker releases the camera itself, immediately or when a stuck read returns.</summary>
    public void Stop()
    {
        if (_capture is { } capture)
        {
            capture.Running = false;
            if (capture.Worker?.Join(1500) == false)
            {
                IsRunning = false;
                Status = "The stop is in progress. The camera is not released yet.";
                return;
            }
        }
        IsRunning = false;
        Status = "Stopped.";
    }

    /// <summary>
    /// True when no preview holds the camera — immediately if none holds it. The capture thread of a run
    /// waits here before it opens the camera that the preview had (never the UI thread).
    /// </summary>
    public bool WaitForCameraRelease(TimeSpan wait) => _capture is not { } capture || capture.Released.Wait(wait);

    /// <summary>A preview's worker is still running (diagnostics, tests).</summary>
    public bool CaptureAlive => _capture?.Worker?.IsAlive == true;

    private void RehearseLoop(Capture capture, string camera)
    {
        IFrameSource? source = null;
        var detectors = new List<(RoiDetector Detector, RoiCardViewModel Card)>();
        try
        {
            // opened here, on the capture thread, by name (A-6)
            var demo = CameraCatalog.Resolve(camera, Array.Empty<CameraInfo>()).IsDemo ? new DemoSource { Healthy = _demoHealthy } : null;
            capture.Demo = demo;
            source = CameraCatalog.Open(camera, demo);

            using var frame = new Mat();
            using var gray = new Mat();
            var frameNo = 0;

            while (capture.Running)
            {
                if (_detectorsDirty)
                {
                    foreach (var (old, _) in detectors) old.Dispose(); // release the Mats of the previous set
                    detectors = _cardSnapshot.Select(c => (new RoiDetector(c.Config), c)).ToList();
                    _detectorsDirty = false;
                }

                if (!source.TryRead(frame)) { Thread.Sleep(50); continue; }
                Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                frameNo++;

                var updates = new List<(RoiCardViewModel Card, RoiReading Reading)>();
                foreach (var (det, card) in detectors)
                    updates.Add((card, det.Update(gray)));

                if (frameNo % 2 == 0) // ~15 fps to the UI is sufficient
                {
                    var bmp = frame.ToBitmapSource();
                    bmp.Freeze();
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        Preview = bmp;
                        foreach (var (card, reading) in updates)
                        {
                            card.LiveText = $"{reading.Metric:F3} · {reading.Detail}";
                            card.VerdictText = reading.Verdict.ToString();
                        }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            // Application.Current can be null during shutdown. An access here without a guard would cause
            // an unhandled exception on a background thread, and that exception stops the process
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_capture, capture)) return;   // a newer preview owns the tab now
                Status = $"Rehearse stopped: {ex.Message}";
                IsRunning = false;
            });
        }
        finally
        {
            // the worker releases its own camera, for every way that the worker can stop
            foreach (var (d, _) in detectors) d.Dispose(); // release the Mats of the last set
            try { source?.Dispose(); } catch { /* a driver that fails on release must not stop the process */ }
            capture.Demo = null;
            capture.Released.Set();
        }
    }
}

/// <summary>Review mode (§10.6.7): browse the evidence clips of a session, play, seek.</summary>
/// <summary>One record as the Review tab lists it: radiated (S-), when, who, how it ended, and where its files are.</summary>
public sealed record RecordRow(string Id, string Kind, string When, string Who, string Outcome, string Folder, string? ReportPath, bool HasClips)
{
    /// <summary>A radiated-emissions record (Results\Emissions): the program can verify it the same as the others; the program does not offer notes and archiving for it yet.</summary>
    public bool IsEmissions { get; init; }

    /// <summary>What the list shows first: the EUT or the template, not the folder name (that is the ID, in the tooltip).</summary>
    public string Title { get; init; } = Kind;

    /// <summary>The colour of the verdict dot (<see cref="RecordLook"/>); set where the outcome word alone does not decide it.</summary>
    public string State { get; init; } = RecordLook.State(Outcome);

    public string Glyph => RecordLook.Glyph(Kind);
    public string Verdict => Outcome;

    public string Line => $"{Title} · {When}";
    public string Detail => $"{Id} · {Kind} · {Outcome}" + (Who.Length > 0 ? $" · {Who}" : "") + (HasClips ? " · clips" : "");
}

public sealed class ReviewViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private VideoPlayer? _player;
    private readonly DispatcherTimer _timer = new();

    /// <summary>Every record under Results, newest first.</summary>
    public ObservableCollection<RecordRow> Records { get; } = new();
    /// <summary>The records with evidence clips (kept for what listed them before).</summary>
    public ObservableCollection<string> Sessions { get; } = new();
    public ObservableCollection<string> Clips { get; } = new();

    private RecordRow? _selectedRecord;
    public RecordRow? SelectedRecord
    {
        get => _selectedRecord;
        set
        {
            if (!Set(ref _selectedRecord, value)) return;
            Raise(nameof(HasRecord));
            Raise(nameof(RecordText));
            Raise(nameof(NoClips));
            SelectedSession = value is { HasClips: true } ? value.Id : "";
            if (value is { HasClips: false }) Status = $"{value.Id}: there are no evidence clips (the template had no camera channel). Open report shows the record.";
        }
    }
    public bool HasRecord => SelectedRecord is not null;
    /// <summary>A record is selected and it has no evidence clips: the Playback pane says so and does not stay a black rectangle.</summary>
    public bool NoClips => SelectedRecord is { HasClips: false };
    public string RecordText => SelectedRecord is null ? "Select a record to open its report, verify it or add a note." : $"{SelectedRecord.Line}\n{SelectedRecord.Detail}";

    /// <summary>Reads what the Results folder holds: the kind, time, operator and outcome of each record from its own file.</summary>
    private void LoadRecords()
    {
        Records.Clear();
        if (!Directory.Exists(_owner.Data.Results)) return;
        var rows = new List<(DateTimeOffset At, RecordRow Row)>();
        // radiated emissions keep their records one level down (Results\Emissions\<record>): the list shows them with
        // the other records, and the Emissions folder itself is not a record
        var emissionsRoot = Caffeinated.Data.EmissionsRecords.Root(_owner.Data);
        if (Directory.Exists(emissionsRoot))
            foreach (var dir in Directory.EnumerateDirectories(emissionsRoot))
            {
                var id = Path.GetFileName(dir);
                var report = Caffeinated.Data.SessionReport.LatestIn(dir); // the newest amendment after a note is added
                try
                {
                    var r = Caffeinated.Data.JsonStore.Load<Caffeinated.Core.EmissionsRun>(Path.Combine(dir, Caffeinated.Data.EmissionsRecords.RunFileName));
                    rows.Add((r.StartedAt, new RecordRow(id, "emissions", r.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), r.Operator, r.Verdict, dir,
                        File.Exists(report) ? report : null, false) { IsEmissions = true, Title = r.Template.Name + (r.Simulated ? " · rehearsal" : "") }));
                }
                catch (Exception ex)
                {
                    rows.Add((Directory.GetLastWriteTimeUtc(dir), new RecordRow(id, "emissions", Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm"), "",
                        $"not readable: {ex.Message}", dir, File.Exists(report) ? report : null, false) { IsEmissions = true, Title = id }));
                }
            }
        // conducted emissions the same (Results\Conducted\<record>)
        var conductedRoot = Caffeinated.Data.ConductedRecords.Root(_owner.Data);
        if (Directory.Exists(conductedRoot))
            foreach (var dir in Directory.EnumerateDirectories(conductedRoot))
            {
                var id = Path.GetFileName(dir);
                var report = Caffeinated.Data.SessionReport.LatestIn(dir);
                try
                {
                    var r = Caffeinated.Data.JsonStore.Load<Caffeinated.Core.ConductedRun>(Path.Combine(dir, Caffeinated.Data.ConductedRecords.RunFileName));
                    rows.Add((r.StartedAt, new RecordRow(id, "conducted", r.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), r.Operator, r.Verdict, dir,
                        File.Exists(report) ? report : null, false) { IsEmissions = true, Title = r.Template.Name + (r.Simulated ? " · rehearsal" : "") }));
                }
                catch (Exception ex)
                {
                    rows.Add((Directory.GetLastWriteTimeUtc(dir), new RecordRow(id, "conducted", Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm"), "",
                        $"not readable: {ex.Message}", dir, File.Exists(report) ? report : null, false) { IsEmissions = true, Title = id }));
                }
            }
        foreach (var dir in Directory.EnumerateDirectories(_owner.Data.Results))
        {
            if (Path.GetFullPath(dir).Equals(Path.GetFullPath(emissionsRoot), StringComparison.OrdinalIgnoreCase)) continue;
            if (Path.GetFullPath(dir).Equals(Path.GetFullPath(conductedRoot), StringComparison.OrdinalIgnoreCase)) continue;
            var id = Path.GetFileName(dir);
            var report = Caffeinated.Data.SessionReport.LatestIn(dir);
            var hasClips = Directory.Exists(Path.Combine(dir, "clips")) && Directory.EnumerateFiles(Path.Combine(dir, "clips"), "*.avi").Any();
            try
            {
                var radiated = Path.Combine(dir, "session.json");
                if (File.Exists(radiated))
                {
                    var s = Caffeinated.Data.JsonStore.Load<Caffeinated.Core.TestSession>(radiated);
                    var named = s.Details?.Eut?.Trim() ?? "";
                    var title = (named.Length > 0 ? named : s.Purpose.Length > 0 ? s.Purpose : "radiated") + (s.Simulated ? " · rehearsal" : "");
                    // "completed" is how the run ended, not a verdict: the dot shows the class of the report — completed
                    // with no failed point is good, a failed point is bad, anything that ended early is a warning
                    var failed = s.Points.Count(p => p.Verdict == Caffeinated.Core.PointVerdict.Fail);
                    var outcome = failed > 0 ? $"{s.Outcome} · {failed} point(s) failed" : s.Outcome;
                    var state = failed > 0 ? RecordLook.Bad : RecordLook.State(s.Outcome);
                    rows.Add((s.StartedAt, new RecordRow(id, "radiated", s.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), s.Operator, outcome, dir, File.Exists(report) ? report : null, hasClips) { Title = title, State = state }));
                }
                else rows.Add((Directory.GetLastWriteTimeUtc(dir), new RecordRow(id, "record", Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm"), "", "(no session file)", dir, File.Exists(report) ? report : null, hasClips) { Title = id }));
            }
            catch (Exception ex)
            {
                rows.Add((Directory.GetLastWriteTimeUtc(dir), new RecordRow(id, "record", Directory.GetLastWriteTime(dir).ToString("yyyy-MM-dd HH:mm"), "", $"not readable: {ex.Message}", dir, File.Exists(report) ? report : null, hasClips) { Title = id }));
            }
        }
        foreach (var (_, row) in rows.OrderByDescending(r => r.At)) Records.Add(row);
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand PlayPauseCommand { get; }

    public ReviewViewModel(MainViewModel owner)
    {
        _owner = owner;
        RefreshCommand = new RelayCommand(Refresh);
        PlayPauseCommand = new RelayCommand(PlayPause, () => _player is not null);
        _timer.Tick += (_, _) => Advance();
        Refresh();
    }

    private string _selectedSession = "";
    public string SelectedSession
    {
        get => _selectedSession;
        set { Set(ref _selectedSession, value); LoadClips(); }
    }

    private string _selectedClip = "";
    public string SelectedClip
    {
        get => _selectedClip;
        set { Set(ref _selectedClip, value); OpenClip(); }
    }

    private BitmapSource? _frameImage;
    public BitmapSource? FrameImage { get => _frameImage; private set => Set(ref _frameImage, value); }

    private int _frameIndex;
    public int FrameIndex
    {
        get => _frameIndex;
        set { Set(ref _frameIndex, value); RenderCurrent(); Raise(nameof(PositionText)); }
    }

    public int MaxFrame => Math.Max(0, (_player?.FrameCount ?? 1) - 1);
    public string PositionText => _player is null ? "" : $"{FrameIndex + 1} / {_player.FrameCount}";

    private bool _playing;
    public string PlayPauseText => _playing ? "Pause" : "Play";
    public string PlayPauseGlyph => _playing ? "Pause" : "Play";

    private string _status = "This tab shows the clips that the program records during monitored runs (Results/<session>/clips).";
    public string Status { get => _status; set => Set(ref _status, value); }

    public void Refresh()
    {
        StopPlayback();
        var keep = SelectedRecord?.Id;
        LoadRecords();
        Sessions.Clear();
        foreach (var r in Records.Where(r => r.HasClips)) Sessions.Add(r.Id);
        Status = Records.Count == 0 ? "There are no records. The record of a run shows here when the run closes."
               : Sessions.Count == 0 ? $"{Records.Count} record(s). None has evidence clips (a template with a camera channel makes them)."
               : $"{Records.Count} record(s), {Sessions.Count} with clips.";
        SelectedRecord = Records.FirstOrDefault(r => r.Id == keep) ?? Records.FirstOrDefault();
    }

    private void LoadClips()
    {
        StopPlayback();
        Clips.Clear();
        if (string.IsNullOrEmpty(SelectedSession)) return;
        var dir = Path.Combine(_owner.Data.Results, SelectedSession, "clips");
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*.avi").OrderBy(f => f))
            Clips.Add(Path.GetFileName(f));
        if (Clips.Count > 0) SelectedClip = Clips[0];
    }

    private void OpenClip()
    {
        StopPlayback();
        _player?.Dispose();
        _player = null;
        FrameImage = null;
        if (string.IsNullOrEmpty(SelectedClip) || string.IsNullOrEmpty(SelectedSession)) return;

        try
        {
            var path = Path.Combine(_owner.Data.Results, SelectedSession, "clips", SelectedClip);
            _player = new VideoPlayer(path);
            _timer.Interval = TimeSpan.FromSeconds(1.0 / _player.Fps);
            _frameIndex = 0;
            Raise(nameof(FrameIndex)); Raise(nameof(MaxFrame)); Raise(nameof(PositionText));
            RenderCurrent();
            Status = $"{SelectedClip}: {_player.FrameCount} frames @ {_player.Fps:F0} fps";
        }
        catch (Exception ex) { Status = $"The program could not open the clip: {ex.Message}"; }
    }

    private void RenderCurrent()
    {
        if (_player is null) return;
        using var frame = new Mat();
        if (_player.ReadFrameAt(FrameIndex, frame))
        {
            var bmp = frame.ToBitmapSource();
            bmp.Freeze();
            FrameImage = bmp;
        }
    }

    private void PlayPause()
    {
        if (_player is null) return;
        _playing = !_playing;
        if (_playing) _timer.Start(); else _timer.Stop();
        Raise(nameof(PlayPauseText)); Raise(nameof(PlayPauseGlyph)); Raise(nameof(PlayPauseGlyph));
    }

    private void Advance()
    {
        if (_player is null) { StopPlayback(); return; }
        if (FrameIndex >= MaxFrame) { StopPlayback(); return; }
        FrameIndex++;
    }

    private void StopPlayback()
    {
        _timer.Stop();
        _playing = false;
        Raise(nameof(PlayPauseText)); Raise(nameof(PlayPauseGlyph)); Raise(nameof(PlayPauseGlyph));
    }
}
