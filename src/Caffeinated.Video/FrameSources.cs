using OpenCvSharp;

namespace Caffeinated.Video;

/// <summary>
/// The source of the frames (design-plan §10.6.4). The engine never talks to a camera
/// directly. A source is replaceable: a real webcam, a video file (replay/tests), or a
/// synthetic generator. This is the video equivalent of the transport abstraction.
/// </summary>
public interface IFrameSource : IDisposable
{
    string Name { get; }
    double Fps { get; }

    /// <summary>Reads the next frame into <paramref name="frame"/>; false = none available.</summary>
    bool TryRead(Mat frame);
}

/// <summary>A physical camera through OpenCV (DirectShow on Windows — the shielded bench webcam).</summary>
public sealed class WebcamSource : IFrameSource
{
    private readonly VideoCapture _capture;

    public string Name { get; }
    public double Fps => _capture.Fps > 0 ? _capture.Fps : 30;

    /// <param name="name">The name of the camera as <see cref="CameraCatalog"/> lists it: the record tells which camera, not only which port.</param>
    public WebcamSource(int cameraIndex, string? name = null, int width = 1280, int height = 720)
    {
        Name = name is null ? $"webcam:{cameraIndex}" : $"webcam:{name} [{cameraIndex}]";
        _capture = new VideoCapture(cameraIndex, VideoCaptureAPIs.DSHOW);
        if (!_capture.IsOpened())
            throw new InvalidOperationException($"Camera {cameraIndex} did not open — it is disconnected, another program uses it, or the index is incorrect");
        _capture.Set(VideoCaptureProperties.FrameWidth, width);
        _capture.Set(VideoCaptureProperties.FrameHeight, height);
    }

    public bool TryRead(Mat frame) => _capture.Read(frame) && !frame.Empty();

    public void Dispose() => _capture.Dispose();
}

/// <summary>A recorded file as a source: for replay analysis, and for CI to use real decode paths.</summary>
public sealed class VideoFileSource : IFrameSource
{
    private readonly VideoCapture _capture;

    public string Name { get; }
    public double Fps => _capture.Fps > 0 ? _capture.Fps : 30;

    public VideoFileSource(string path)
    {
        Name = $"file:{Path.GetFileName(path)}";
        _capture = new VideoCapture(path);
        if (!_capture.IsOpened())
            throw new InvalidOperationException($"The program could not open the video file '{path}'");
    }

    public bool TryRead(Mat frame) => _capture.Read(frame) && !frame.Empty();

    public void Dispose() => _capture.Dispose();
}
