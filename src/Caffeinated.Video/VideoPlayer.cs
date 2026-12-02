using OpenCvSharp;

namespace Caffeinated.Video;

/// <summary>
/// Seekable playback of a recorded clip (Review mode, §10.6.7). Random access by
/// frame index: MJPG clips are intra-only, so a seek is exact and cheap.
/// </summary>
public sealed class VideoPlayer : IDisposable
{
    private readonly VideoCapture _capture;

    public string Path { get; }
    public int FrameCount { get; }
    public double Fps { get; }

    public VideoPlayer(string path)
    {
        Path = path;
        _capture = new VideoCapture(path);
        if (!_capture.IsOpened())
            throw new InvalidOperationException($"The program could not open the clip '{path}'");
        FrameCount = (int)_capture.Get(VideoCaptureProperties.FrameCount);
        Fps = _capture.Fps > 0 ? _capture.Fps : 30;
    }

    /// <summary>Reads the frame at <paramref name="index"/>; false after the end.</summary>
    public bool ReadFrameAt(int index, Mat frame)
    {
        if (index < 0 || (FrameCount > 0 && index >= FrameCount)) return false;
        _capture.Set(VideoCaptureProperties.PosFrames, index);
        return _capture.Read(frame) && !frame.Empty();
    }

    public void Dispose() => _capture.Dispose();
}

/// <summary>The stored camera setup of the Rehearse tab: CaffeinatedData/video.rois.json.</summary>
public sealed class VideoRoiFile
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    /// <summary>The camera by name as <see cref="CameraCatalog"/> lists it, "demo" for the synthetic source, or (older files) an index.</summary>
    public string Camera { get; set; } = "0";

    public List<RoiConfig> Rois { get; set; } = new();
}
