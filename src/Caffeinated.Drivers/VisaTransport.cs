using System.Runtime.InteropServices;
using System.Text;

namespace Caffeinated.Drivers;

/// <summary>
/// VISA transport with dynamic library loading (design-plan §11.5): the program finds the VISA DLL
/// at runtime from the configuration and never hard-links it. The VISA of any vendor
/// (NI, Keysight, R&S) works, and a machine with more than one VISA can select one explicitly.
/// The interop layer comes from the rackmap/chaincheck diagnostics, which were proven on the bench.
/// </summary>
public sealed class VisaTransport : ITransport
{
    private const uint VI_ATTR_TMO_VALUE = 0x3FFF001A;
    private const uint VI_ATTR_TERMCHAR = 0x3FFF0018;
    private const uint VI_ATTR_TERMCHAR_EN = 0x3FFF0038;
    private const int VI_ERROR_TMO = unchecked((int)0xBFFF0015);
    private const int VI_SUCCESS_MAX_CNT = 0x3FFF0006;

    /// <summary>
    /// A VISA status in words that tell an operator what to do. The text keeps the code for a person who looks it
    /// up ("no instrument answers at this address (VI_ERROR_RSRC_NFOUND, 0xBFFF0011)"). The codes are those of the
    /// VISA specification (VPP-4.3). They are the same in NI-VISA, Keysight IO Libraries and R&S VISA.
    /// </summary>
    public static string Describe(int status)
    {
        var (name, words) = unchecked((uint)status) switch
        {
            0xBFFF0011 => ("VI_ERROR_RSRC_NFOUND", "no instrument answers at this address — examine the address in NI MAX or Keysight Connection Expert, and make sure that the instrument is on and is connected to the network or the bus"),
            0xBFFF000E => ("VI_ERROR_INV_OBJECT", "the VISA session is not valid now"),
            0xBFFF0015 => ("VI_ERROR_TMO", "timed out — the instrument did not answer in the permitted time"),
            0xBFFF0016 => ("VI_ERROR_INV_EXPR", "the address is not a valid VISA resource name"),
            0xBFFF0072 => ("VI_ERROR_RSRC_LOCKED", "the instrument is locked by another program (TDK, EMC32 or another Caffeinated EMC)"),
            0xBFFF0074 => ("VI_ERROR_RSRC_BUSY", "the instrument is busy with another session"),
            0xBFFF00A6 => ("VI_ERROR_CONN_LOST", "the connection to the instrument stopped"),
            0xBFFF00A1 => ("VI_ERROR_ABORT", "the operation was stopped"),
            0xBFFF003E => ("VI_ERROR_IO", "an I/O error on the bus or network"),
            0xBFFF00BA => ("VI_ERROR_NCIC", "this PC is not the GPIB controller in charge"),
            0xBFFF00BB => ("VI_ERROR_NLISTENERS", "no listener on the GPIB bus at this address — the instrument is off or its address is different"),
            0xBFFF0034 => ("VI_ERROR_SYSTEM_ERROR", "a VISA system error"),
            0xBFFF00A4 => ("VI_ERROR_LIBRARY_NFOUND", "the program did not find a VISA driver library"),
            _ => ("", "")
        };
        return name.Length == 0 ? $"VISA status 0x{status:X8}" : $"{words} ({name}, 0x{status:X8})";
    }

    private readonly VisaLibrary _lib;
    private readonly string _resource;
    private readonly bool _stopOnLf;
    private uint _session;
    private bool _open;

    public string Descriptor => $"visa://{_resource} ({_lib.DllPath})";
    public bool IsOpen => _open;

    /// <param name="stopOnLf">
    /// Stop each read at a line feed and do not wait for EOI. The TS-RSP answers
    /// "  R&amp;S,IEC-TTL-INTERFACE,…\r\n" WITHOUT EOI (bench, 2026-09-21): a read that stops only at EOI
    /// gets the timeout, although the full reply is already in the buffer.
    /// </param>
    public VisaTransport(string resource, string? dllPath = null, bool stopOnLf = false)
    {
        _resource = resource;
        _stopOnLf = stopOnLf;
        _lib = VisaLibrary.Get(dllPath ?? "visa32.dll");
    }

    public void Open()
    {
        if (_open) return;
        var status = _lib.Open(_lib.ResourceManager, _resource, 0, 2000, out _session);
        if (status < 0) throw new TransportException($"viOpen('{_resource}') failed: {Describe(status)}");
        _open = true;
        if (_stopOnLf)
        {
            // without these attributes, each read of an instrument that sends no EOI times out with its
            // reply in the buffer. The flag is there to prevent exactly that failure, thus the transport
            // does not ignore a refusal
            if (_lib.SetAttribute(_session, VI_ATTR_TERMCHAR, 0x0A) < 0 ||
                _lib.SetAttribute(_session, VI_ATTR_TERMCHAR_EN, 1) < 0)
            {
                Close();
                throw new TransportException($"'{_resource}': the VISA library refused the line-feed read termination");
            }
        }
    }

    public void Close()
    {
        if (!_open) return;
        _lib.Close(_session);
        _open = false;
    }

    public void Write(string command) => WriteBytes(command, command + "\n");

    /// <summary>This write adds no terminator. VISA still asserts EOI on the last byte (VI_ATTR_SEND_END_EN default).</summary>
    public void WriteRaw(string command) => WriteBytes(command, command);

    private void WriteBytes(string command, string onTheWire)
    {
        EnsureOpen();
        var bytes = Encoding.ASCII.GetBytes(onTheWire);
        var status = _lib.Write(_session, bytes, (uint)bytes.Length, out _);
        if (status < 0) throw new TransportException($"viWrite('{command}') failed: {Describe(status)}");
    }

    public const int MaxReplyChars = 32 << 20;

    public string ReadLine(int timeoutMs)
    {
        EnsureOpen();
        _lib.SetAttribute(_session, VI_ATTR_TMO_VALUE, (uint)timeoutMs);
        var buffer = new byte[65536];
        var reply = new StringBuilder();
        while (true)
        {
            var status = _lib.Read(_session, buffer, (uint)buffer.Length, out var count);
            // only a timeout is a timeout: no listener, a lost connection or a dead session are
            // transport failures. They must not be tried again as if the instrument were only slow
            if (status == VI_ERROR_TMO) throw new TimeoutException($"viRead on '{_resource}' timed out after {timeoutMs} ms");
            if (status < 0) throw new TransportException($"viRead on '{_resource}' failed: {Describe(status)}");
            reply.Append(Encoding.ASCII.GetString(buffer, 0, (int)count));
            if (status != VI_SUCCESS_MAX_CNT) break; // END or termchar: the reply is complete
            // the scan trace of an EMI receiver is the longest correct reply: 34 001 points of 1-18 GHz as ASCII
            // (frequency, level) pairs is approximately 1 MB. Thus the limit that stops a runaway reply is much
            // more than that
            if (reply.Length > MaxReplyChars) throw new TransportException($"viRead on '{_resource}': the reply is longer than {MaxReplyChars / (1 << 20)} MB");
        }
        if (reply.Length == 0) throw new TimeoutException($"viRead on '{_resource}' gave an empty reply");
        return reply.ToString().Trim('\r', '\n', ' ', '\0');
    }

    public string Query(string command, int timeoutMs)
    {
        Write(command);
        return ReadLine(timeoutMs);
    }

    public void Clear()
    {
        EnsureOpen();
        // Selected Device Clear: it empties the input buffer and the output queue of the instrument
        // (a late reply is discarded here) and resets its parser. It does not change the settings (488.2)
        var status = _lib.Clear(_session);
        if (status < 0) throw new TransportException($"viClear on '{_resource}' failed: {Describe(status)}");
    }

    public void Dispose() => Close();

    /// <summary>
    /// Lists the resources that the VISA installation can see (viFindRsrc/viFindNext).
    /// Devices → Scan uses this function to find instruments. Read-only: the function opens nothing.
    /// </summary>
    public static IReadOnlyList<string> FindResources(string pattern = "?*INSTR", string? dllPath = null)
    {
        var lib = VisaLibrary.Get(dllPath ?? "visa32.dll");
        var results = new List<string>();
        var desc = new byte[256];

        var status = lib.FindRsrc(lib.ResourceManager, pattern, out var findList, out var count, desc);
        if (status < 0) return results; // no matches (VI_ERROR_RSRC_NFOUND), or the library does not support find
        try
        {
            for (var i = 0; i < count; i++)
            {
                // a C string: it stops at the first NUL. The bytes after the NUL are those that a longer name left there
                var end = Array.IndexOf(desc, (byte)0);
                results.Add(Encoding.ASCII.GetString(desc, 0, end < 0 ? desc.Length : end));
                if (i + 1 < count && lib.FindNext(findList, desc) < 0) break;
            }
        }
        finally { lib.Close(findList); }
        return results;
    }

    private void EnsureOpen()
    {
        if (!_open) throw new TransportException($"Transport '{Descriptor}' is not open");
    }

    /// <summary>One loaded VISA implementation. All users of one DLL path share it.</summary>
    private sealed class VisaLibrary
    {
        private static readonly Dictionary<string, VisaLibrary> Cache = new(StringComparer.OrdinalIgnoreCase);

        public string DllPath { get; }
        public uint ResourceManager { get; }

        public delegate int ViOpenDefaultRm(out uint sesn);
        public delegate int ViOpen(uint sesn, [MarshalAs(UnmanagedType.LPStr)] string name, uint mode, uint timeout, out uint vi);
        public delegate int ViClose(uint vi);
        public delegate int ViSetAttribute(uint vi, uint attr, uint value);
        public delegate int ViWrite(uint vi, byte[] buf, uint count, out uint ret);
        public delegate int ViRead(uint vi, byte[] buf, uint count, out uint ret);
        public delegate int ViFindRsrc(uint sesn, [MarshalAs(UnmanagedType.LPStr)] string expr, out uint findList, out uint retCnt, byte[] desc);
        public delegate int ViFindNext(uint findList, byte[] desc);
        public delegate int ViClear(uint vi);

        public ViOpen Open { get; }
        public ViClear Clear { get; }
        public ViClose Close { get; }
        public ViSetAttribute SetAttribute { get; }
        public ViWrite Write { get; }
        public ViRead Read { get; }
        public ViFindRsrc FindRsrc { get; }
        public ViFindNext FindNext { get; }

        public static VisaLibrary Get(string dllPath)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(dllPath, out var lib)) return lib;
                lib = new VisaLibrary(dllPath);
                Cache[dllPath] = lib;
                return lib;
            }
        }

        private VisaLibrary(string dllPath)
        {
            DllPath = dllPath;
            if (!NativeLibrary.TryLoad(dllPath, out var handle))
                throw new TransportException(
                    $"The program could not load the VISA library '{dllPath}'. Install a VISA (NI/Keysight/R&S) or give the path with ?dll=.");

            T Bind<T>(string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));

            var openRm = Bind<ViOpenDefaultRm>("viOpenDefaultRM");
            Open = Bind<ViOpen>("viOpen");
            Close = Bind<ViClose>("viClose");
            SetAttribute = Bind<ViSetAttribute>("viSetAttribute");
            Write = Bind<ViWrite>("viWrite");
            Read = Bind<ViRead>("viRead");
            FindRsrc = Bind<ViFindRsrc>("viFindRsrc");
            FindNext = Bind<ViFindNext>("viFindNext");
            Clear = Bind<ViClear>("viClear");

            var status = openRm(out var rm);
            if (status < 0) throw new TransportException($"viOpenDefaultRM through '{dllPath}' failed: {Describe(status)}");
            ResourceManager = rm;
        }
    }
}
