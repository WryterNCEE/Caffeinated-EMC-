using OpenCvSharp;

namespace Caffeinated.Video;

/// <summary>
/// Rolling pre-event frame buffer (§10.6.3): the buffer compresses each frame to JPEG on
/// arrival (bounded memory) and keeps the frames of the last N seconds. When an event
/// occurs, the contents of the buffer become the pre-roll of an evidence clip. The buffer
/// appends post-roll frames live until the clip closes. Clips are MJPG .avi: all players
/// can decode them, no codec licence is necessary, and an assessor can examine them.
/// </summary>
public sealed class ClipBuffer : IDisposable
{
    private readonly object _gate = new();
    private readonly Queue<(DateTimeOffset At, byte[] Jpeg)> _ring = new();
    private readonly double _preRollSeconds;

    private VideoWriter? _activeClip;
    private int _postFramesRemaining;
    private Size _frameSize;
    private readonly Mat _scaled = new();
    public string? LastClipPath { get; private set; }

    public ClipBuffer(double preRollSeconds = 5, int maxWidth = 960) { _preRollSeconds = preRollSeconds; MaxWidth = maxWidth; }

    /// <summary>
    /// The buffer scales down frames wider than this before it encodes them (a 1080p webcam frame is ~4× the
    /// JPEG work and ring memory of a 960-wide frame, and more is not necessary for evidence). 0 = as captured.
    /// The buffer writes the clips and pictures at this size, but detection runs on the full frame.
    /// </summary>
    public int MaxWidth { get; set; }

    /// <summary>JPEG quality for the ring, the frames of the clips and the pictures (at 80, a LED and a display stay legible at ~⅓ the bytes of 95).</summary>
    public int JpegQuality { get; set; } = 80;

    /// <summary>Every captured frame goes through here, with or without an event.</summary>
    public void Push(Mat frame)
    {
        lock (_gate)
        {
            var src = frame;
            if (MaxWidth > 0 && frame.Width > MaxWidth)
            {
                Cv2.Resize(frame, _scaled, new Size(MaxWidth, Math.Max(1, frame.Height * MaxWidth / frame.Width)), 0, 0, InterpolationFlags.Area);
                src = _scaled;
            }
            _frameSize = src.Size();
            Cv2.ImEncode(".jpg", src, out var jpeg, new ImageEncodingParam(ImwriteFlags.JpegQuality, JpegQuality));
            var now = DateTimeOffset.UtcNow;
            _ring.Enqueue((now, jpeg));
            while (_ring.Count > 0 && (now - _ring.Peek().At).TotalSeconds > _preRollSeconds)
                _ring.Dequeue();

            if (_activeClip is not null)
            {
                _activeClip.Write(src);
                if (--_postFramesRemaining <= 0) CloseClipLocked();
            }
        }
    }

    /// <summary>The newest buffered frame (it is already JPEG: a picture uses one file write and no re-encode), or null.</summary>
    public (DateTimeOffset At, byte[] Jpeg)? Latest()
    {
        lock (_gate) return _ring.Count == 0 ? null : _ring.Last();
    }

    /// <summary>The newest buffered frame at or before <paramref name="at"/> (the oldest frame if none is that old), or null if the ring is empty.</summary>
    public (DateTimeOffset At, byte[] Jpeg)? SnapshotAt(DateTimeOffset at)
    {
        lock (_gate)
        {
            if (_ring.Count == 0) return null;
            (DateTimeOffset At, byte[] Jpeg)? pick = null;
            foreach (var f in _ring)
            {
                if (f.At > at) break;
                pick = f;
            }
            return pick ?? _ring.Peek();
        }
    }

    /// <summary>Frames in the ring (diagnostics/tests).</summary>
    public int Count { get { lock (_gate) return _ring.Count; } }

    /// <summary>
    /// Starts an evidence clip: writes the buffered pre-roll immediately, then appends
    /// the pushed frames for <paramref name="postRollFrames"/> more frames.
    /// Returns the clip path (null if the buffer already writes a clip: one clip at a time).
    /// </summary>
    public string? BeginClip(string directory, string label, double fps, int postRollFrames)
    {
        lock (_gate)
        {
            if (_activeClip is not null) return null;
            if (_ring.Count == 0 || _frameSize.Width == 0) return null;

            Directory.CreateDirectory(directory);
            var safe = string.Join("_", label.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(directory, $"clip-{DateTime.Now:yyyyMMdd-HHmmss}-{safe}.avi");

            _activeClip = new VideoWriter(path, FourCC.MJPG, Math.Max(fps, 1), _frameSize);
            if (!_activeClip.IsOpened())
            {
                _activeClip.Dispose();
                _activeClip = null;
                return null;
            }

            foreach (var (_, jpeg) in _ring)
            {
                using var m = Cv2.ImDecode(jpeg, ImreadModes.Color);
                if (!m.Empty() && m.Size() == _frameSize) _activeClip.Write(m);
            }
            _postFramesRemaining = postRollFrames;
            LastClipPath = path;
            return path;
        }
    }

    private void CloseClipLocked()
    {
        _activeClip?.Release();
        _activeClip?.Dispose();
        _activeClip = null;
    }

    public void Dispose()
    {
        lock (_gate) { CloseClipLocked(); _ring.Clear(); _scaled.Dispose(); }
    }
}
