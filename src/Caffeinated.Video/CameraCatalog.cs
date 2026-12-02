using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Caffeinated.Video;

/// <summary>One camera as Windows lists it: its DirectShow index and a name that is unique on this PC.</summary>
public sealed record CameraInfo(int Index, string Name);

/// <summary>
/// The cameras on this PC, by name (roadmap A-6). An index changes when a person connects a USB camera
/// to a different port or adds a second camera; the name does not change. The list is the video-input
/// category of DirectShow in its own order. The DirectShow backend of OpenCV gives numbers to the same
/// devices in that order, so a name resolves to the index that <see cref="WebcamSource"/> opens. Two
/// identical cameras get the different names "Name", "Name #2". A stored choice is a name, "demo", or
/// (older files) an index.
/// </summary>
public static class CameraCatalog
{
    public const string Demo = "demo";

    /// <summary>The connected cameras; empty if there are none or if Windows could not list them.</summary>
    public static IReadOnlyList<CameraInfo> List()
    {
        try { return Unique(DirectShowNames()); }
        catch (Exception ex) when (ex is COMException or InvalidCastException or PlatformNotSupportedException or TypeLoadException)
        {
            return Array.Empty<CameraInfo>();
        }
    }

    /// <summary>Names in DirectShow order. A name that occurs again gets the mark "#2", "#3"…, so that each name identifies one camera.</summary>
    public static IReadOnlyList<CameraInfo> Unique(IEnumerable<string> names)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CameraInfo>();
        var index = 0;
        foreach (var raw in names)
        {
            var name = string.IsNullOrWhiteSpace(raw) ? "Camera" : raw.Trim();
            seen[name] = seen.TryGetValue(name, out var n) ? n + 1 : 1;
            list.Add(new CameraInfo(index++, seen[name] == 1 ? name : $"{name} #{seen[name]}"));
        }
        return list;
    }

    /// <summary>What a stored choice means on this PC now.</summary>
    public sealed record Choice(bool IsDemo, int? Index, string Name, string? Problem);

    public static Choice Resolve(string stored, IReadOnlyList<CameraInfo> cameras)
    {
        var s = (stored ?? "").Trim();
        if (s.Length == 0 || s.Equals(Demo, StringComparison.OrdinalIgnoreCase)) return new Choice(true, null, Demo, null);
        if (cameras.FirstOrDefault(c => c.Name.Equals(s, StringComparison.OrdinalIgnoreCase)) is { } named)
            return new Choice(false, named.Index, named.Name, null);
        // a file from the time before cameras had names: the index, and the camera that is at that index now
        if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            return new Choice(false, index, cameras.FirstOrDefault(c => c.Index == index)?.Name ?? $"camera {index}", null);
        var connected = cameras.Count == 0 ? "none" : string.Join(", ", cameras.Select(c => $"'{c.Name}'"));
        return new Choice(false, null, s, $"Camera '{s}' is not connected (connected: {connected}).");
    }

    /// <summary>
    /// Opens a stored choice. Call it on the thread that will read the frames, never on the UI thread:
    /// a DirectShow open can take seconds, or can hang on a camera that a different program holds.
    /// </summary>
    public static IFrameSource Open(string stored, DemoSource? demo = null)
    {
        if (Resolve(stored, Array.Empty<CameraInfo>()).IsDemo) return demo ?? new DemoSource();
        var choice = Resolve(stored, List());
        if (choice.IsDemo) return demo ?? new DemoSource();
        if (choice.Problem is not null || choice.Index is not { } index) throw new InvalidOperationException(choice.Problem);
        return new WebcamSource(index, choice.Name);
    }

    // ── DirectShow: ICreateDevEnum over CLSID_VideoInputDeviceCategory, "FriendlyName" from each moniker ──

    private static readonly Guid SystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputDeviceCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig] int CreateClassEnumerator([In] ref Guid category, out IEnumMoniker? enumMoniker, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string propName, [MarshalAs(UnmanagedType.Struct)] out object? value, IntPtr errorLog);
        [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string propName, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
    }

    private static List<string> DirectShowNames()
    {
        var names = new List<string>();
        if (!OperatingSystem.IsWindows()) return names;
        var type = Type.GetTypeFromCLSID(SystemDeviceEnum, throwOnError: false);
        if (type is null || Activator.CreateInstance(type) is not ICreateDevEnum devEnum) return names;
        IEnumMoniker? monikers = null;
        try
        {
            var category = VideoInputDeviceCategory;
            if (devEnum.CreateClassEnumerator(ref category, out monikers, 0) != 0 || monikers is null) return names; // S_FALSE: none
            var one = new IMoniker[1];
            while (monikers.Next(1, one, IntPtr.Zero) == 0)
            {
                var moniker = one[0];
                object? bag = null;
                try
                {
                    var iid = typeof(IPropertyBag).GUID;
                    moniker.BindToStorage(null!, null!, ref iid, out bag);
                    names.Add(bag is IPropertyBag props && props.Read("FriendlyName", out var value, IntPtr.Zero) == 0 && value is string s ? s : "Camera");
                }
                finally
                {
                    if (bag is not null) Marshal.ReleaseComObject(bag);
                    Marshal.ReleaseComObject(moniker);
                }
            }
        }
        finally
        {
            if (monikers is not null) Marshal.ReleaseComObject(monikers);
            Marshal.ReleaseComObject(devEnum);
        }
        return names;
    }
}
