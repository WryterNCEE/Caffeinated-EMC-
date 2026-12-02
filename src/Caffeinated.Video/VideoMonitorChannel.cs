using Caffeinated.Core;
using Caffeinated.Drivers;
using OpenCvSharp;

namespace Caffeinated.Video;

/// <summary>Configuration for the ROI monitoring of one camera.</summary>
public sealed class VideoChannelConfig
{
    public string Name { get; set; } = "EUT camera";
    public MonitorPolicy Policy { get; set; } = MonitorPolicy.LogOnly;
    public List<RoiConfig> Rois { get; set; } = new();
    public int LearnFrames { get; set; } = DetectionDefaults.LearnFrames;
    public double PreRollSeconds { get; set; } = 5;
    public double PostRollSeconds { get; set; } = 3;

    /// <summary>The folder for evidence clips; empty = clips disabled.</summary>
    public string ClipDirectory { get; set; } = "";

    /// <summary>The channel stores and writes frames wider than this scaled down (0 = as captured); refer to <see cref="ClipBuffer.MaxWidth"/>.</summary>
    public int MaxWidth { get; set; } = 960;

    /// <summary>A sample that finds no new frame is Inconclusive only after the camera was silent for this long. A sample between two frames has the reading of the last frame.</summary>
    public int NoFrameTimeoutMs { get; set; } = 1000;
}

/// <summary>
/// The webcam as an EUT monitor channel (§10.6). It uses the same IMonitorChannel socket as
/// ping/TCP/serial (P1.5), so special cases are not necessary in the runner. A capture thread
/// gives every frame to the ROI detectors and the rolling clip buffer. Sample()
/// returns the worst confirmed reading since the previous dwell.
///
/// Camera-health guard (§10.6 non-negotiable): a camera that stops the supply of frames
/// makes the dwell INCONCLUSIVE, never FAIL: a camera glitch is not EUT evidence.
///
/// The capture worker owns the camera (roadmap A-6). It opens the camera (never the UI thread, where a
/// DirectShow open can take seconds or hang) and reads it. When it stops, for any cause, it releases
/// the camera and every native buffer. A camera that does not open makes the channel Inconclusive.
/// </summary>
public sealed class VideoMonitorChannel : IMonitorChannel
{
    private readonly VideoChannelConfig _cfg;
    private readonly Func<IFrameSource> _open;
    private readonly string _sourceName;
    private IFrameSource? _source;          // belongs to the worker: opened, read and disposed on its thread
    private readonly List<RoiDetector> _detectors;
    private readonly ClipBuffer _clips;

    private Thread? _worker;
    private volatile bool _running;
    private volatile string? _fault;       // why the capture thread stopped, if it did
    private bool _released;
    private readonly object _gate = new();
    private RoiReading? _worstSinceSample;
    private long _framesSinceSample;
    private long _spikesSinceSample;       // frames that the detectors skipped as exposure spikes
    private string? _clipSinceSample;
    private string? _readiness;            // what learning found, reported in the first sample that judges (null until learned)
    private string? _notReady;             // a region that cannot judge: the channel stays Inconclusive and tells why

    /// <summary>Frames skipped as exposure spikes, during the life of the channel (diagnostics/tests).</summary>
    public long SpikesTotal { get; private set; }

    private bool _readinessSaid;
    private long _lastFrameTick;           // Environment.TickCount64 of the last frame read; 0 = none yet

    public string Name => _cfg.Name;
    public MonitorPolicy Policy => _cfg.Policy;

    /// <summary>Total frames processed (diagnostics/tests).</summary>
    public long FramesProcessed { get; private set; }

    /// <summary>A source that is already open (tests, a file): also in this case, the worker reads and releases it.</summary>
    public VideoMonitorChannel(VideoChannelConfig cfg, IFrameSource source) : this(cfg, () => source, source.Name) { }

    /// <summary>A source that the worker opens itself: a camera (A-6).</summary>
    /// <param name="sourceName">The name that the channel gives the source before the source is open (in a sample if it never opens).</param>
    public VideoMonitorChannel(VideoChannelConfig cfg, Func<IFrameSource> open, string sourceName)
    {
        _cfg = cfg;
        _open = open;
        _sourceName = sourceName;
        _detectors = cfg.Rois.Select(r => new RoiDetector(r, cfg.LearnFrames)).ToList();
        _clips = new ClipBuffer(cfg.PreRollSeconds, cfg.MaxWidth);
    }

    private string SourceName => _source?.Name ?? _sourceName;

    /// <summary>The thread that opened and released the camera (tests).</summary>
    public int? WorkerThreadId { get; private set; }

    public void Start()
    {
        _running = true;
        _worker = new Thread(CaptureLoop) { IsBackground = true, Name = $"caffeinated-video:{_cfg.Name}" };
        _worker.Start();
    }

    private void CaptureLoop()
    {
        WorkerThreadId = Environment.CurrentManagedThreadId;
        // An exception on a bare thread stops the process, in the middle of a run, with RF keyed. A camera
        // or a clip file that fails is a monitoring problem: record it, and let Sample() report that the
        // channel is Inconclusive from this time on.
        try
        {
            try { _source = _open(); }
            catch (Exception ex) { _fault = $"the camera did not open — {ex.Message}"; return; }
            CaptureFrames(_source);
        }
        catch (Exception ex) { _fault = $"{ex.GetType().Name}: {ex.Message}"; }
        finally { ReleaseResources(); }   // the camera of the worker, released by the worker, for any cause of the stop
    }

    private void CaptureFrames(IFrameSource source)
    {
        using var frame = new Mat();
        using var gray = new Mat();
        while (_running)
        {
            if (!source.TryRead(frame))
            {
                Thread.Sleep(50); // no frame from the source: a webcam glitch, or the file ended. The health guard reports it
                continue;
            }

            Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            _clips.Push(frame);

            var suppressed = false;
            foreach (var d in _detectors)
            {
                var reading = d.Update(gray);
                suppressed |= reading.Suppressed;
                if (reading.Verdict is EutVerdict.Fail or EutVerdict.Degraded)
                {
                    lock (_gate)
                    {
                        if (_worstSinceSample is null || Severity(reading.Verdict) > Severity(_worstSinceSample.Verdict))
                            _worstSinceSample = reading;
                    }
                    if (_cfg.ClipDirectory.Length > 0 && !reading.Sustained)
                    {
                        var clip = _clips.BeginClip(_cfg.ClipDirectory, reading.RoiName, source.Fps,
                            (int)(_cfg.PostRollSeconds * Math.Max(source.Fps, 1)));
                        if (clip is not null)
                            lock (_gate) { _clipSinceSample = clip; }
                    }
                }
            }

            lock (_gate)
            {
                _framesSinceSample++;
                _lastFrameTick = Environment.TickCount64;
                if (suppressed) { _spikesSinceSample++; SpikesTotal++; }
                // learning ended a moment ago: what it found, one time, and if every region can judge
                if (_readiness is null && _detectors.Count > 0 && !_detectors.Any(x => x.Learning))
                {
                    var lines = _detectors.Select(x => x.Readiness()).Where(r => r is not null).Select(r => r!).ToList();
                    _readiness = string.Join("; ", lines.Select(r => $"{r.RoiName}: {r.Text}"));
                    var bad = lines.Where(r => !r.Ok).ToList();
                    if (bad.Count > 0) _notReady = string.Join("; ", bad.Select(r => $"{r.RoiName}: {r.Text}"));
                }
            }
            FramesProcessed++;
        }
    }

    /// <summary>What learning found for every region (null until learned).</summary>
    public string? Readiness { get { lock (_gate) return _readiness; } }

    public ChannelSample Sample()
    {
        if (_fault is { } fault)
            return new ChannelSample(EutVerdict.Inconclusive, $"{SourceName}: capture stopped — {fault}");

        RoiReading? worst;
        long frames, spikes, lastFrameTick;
        string? clip, readiness, notReady;
        lock (_gate)
        {
            worst = _worstSinceSample;
            frames = _framesSinceSample;
            spikes = _spikesSinceSample;
            clip = _clipSinceSample;
            lastFrameTick = _lastFrameTick;
            notReady = _notReady;
            readiness = _readinessSaid ? null : _readiness;
            if (_readiness is not null) _readinessSaid = true;
            _worstSinceSample = null;
            _framesSinceSample = 0;
            _spikesSinceSample = 0;
            _clipSinceSample = null;
        }

        // camera-health guard: a camera that became quiet makes the sample INCONCLUSIVE, never Fail. "Quiet" is
        // measured in time, not in samples: a sampler that asks every 200 ms will often ask between two frames of a
        // 15 fps camera, and the reading of the last frame stays valid until the camera was silent for some time
        var frameNote = $"{frames} frames";
        if (frames == 0)
        {
            if (lastFrameTick == 0)
                return new ChannelSample(EutVerdict.Inconclusive, $"{SourceName}: no frames yet — not judging");
            var silentMs = Environment.TickCount64 - lastFrameTick;
            if (silentMs > _cfg.NoFrameTimeoutMs)
                return new ChannelSample(EutVerdict.Inconclusive,
                    $"{SourceName}: no frames for {silentMs} ms — camera glitch is not EUT evidence");
            frameNote = $"no new frame, last {silentMs} ms ago";
        }

        // a baseline that a detector continues to learn is not a judgement of the EUT: Inconclusive
        if (_detectors.Any(d => d.Learning))
            return new ChannelSample(EutVerdict.Inconclusive, $"{SourceName}: learning its baseline — not judging yet ({frameNote})");

        // learning showed that a region cannot judge (an LED with levels that are too near, a "still" region that moved,
        // a fan region that never moved): the channel stays Inconclusive and tells why. It is never Ok on a blind region
        if (notReady is not null)
            return new ChannelSample(EutVerdict.Inconclusive, $"{SourceName}: not ready — {notReady}");

        // lighting that jumps again and again (fluorescent flicker, people who go past): the detectors skipped most
        // frames, so "nothing seen" is not evidence; the sample reports Inconclusive, and not a quiet Ok
        var spikeNote = spikes > 0 ? $" · {spikes} frame(s) skipped as exposure spikes" : "";
        if (frames >= 4 && spikes * 2 >= frames)
            return new ChannelSample(EutVerdict.Inconclusive, $"{SourceName}: lighting unstable — {spikes} of {frames} frames skipped as exposure spikes; nothing judged");

        var readyNote = readiness is not null ? $" · learned: {readiness}" : "";
        if (worst is null)
            return new ChannelSample(EutVerdict.Ok, $"{SourceName}: all ROIs normal ({frameNote}){spikeNote}{readyNote}");

        var detail = $"{worst.RoiName}: {worst.Detail}" + (clip is not null ? $" · clip: {clip}" : "") + spikeNote + readyNote;
        return new ChannelSample(worst.Verdict, detail);
    }

    private static int Severity(EutVerdict v) => v switch
    {
        EutVerdict.Fail => 3,
        EutVerdict.Degraded => 2,
        EutVerdict.Inconclusive => 1,
        _ => 0
    };

    /// <summary>
    /// Stops the worker and waits a maximum of 3 s for it to release the camera. A DirectShow read that is
    /// stuck can take longer than that; also then, the worker releases everything itself when the read returns.
    /// A channel that was never started releases its buffers here.
    /// </summary>
    public void Dispose()
    {
        _running = false;
        if (_worker is null) { ReleaseResources(); return; }
        _worker.Join(3000);
    }

    /// <summary>True after the worker released the camera (or if it never had it).</summary>
    public bool Released { get { lock (_gate) return _released; } }

    private void ReleaseResources()
    {
        lock (_gate)
        {
            if (_released) return;
            _released = true;
        }
        foreach (var d in _detectors) d.Dispose();
        _clips.Dispose();
        _source?.Dispose();
    }
}
