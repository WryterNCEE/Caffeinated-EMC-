// caffeinated-probe - ETS-Lindgren field-probe bridge (HI-6005): ETSProbe.dll -> SCPI over TCP
//
// ETSProbe.dll is a 32-bit vendor SDK; caffeinated.exe is 64-bit and can't load it in-process.
// So this small 32-bit bridge loads the SDK, opens the probe on a COM port, and serves
// it as a tiny SCPI-over-TCP endpoint on localhost. Caffeinated EMC then reaches the HI-6005 with
// a normal device profile (transport tcp://localhost:<port>, fieldReadCommand READ?) --
// exactly the same path as the LUMILOOP, no new app code.
//
// Protocol (line in / line out, ASCII):
//   *IDN?       -> ETS-Lindgren,HI-6005,<serial>,<sdk>
//   SYST:ERR?   -> 0,"No error"      (Caffeinated EMC's guard layer drains this)
//   READ?       -> <field in V/m>    (triggers a synchronous read on all axes)
//   ZERO        -> OK                (zeroes the probe)
//   QUIT        -> closes the connection
//
// Signatures were confirmed against ETSProbe.dll v1.3.5.0 (see probecheck): __stdcall,
// ETS_CreateProbe(int)->handle, ETS_ReadFieldSynchronous(int)->status,
// ETS_CombinedField(int, out double)->status. Calls are guarded so a surprise can't take
// the bridge down silently.
//
// A field probe is a passive receiver -- this reads only and never enables RF.
// Build: build.cmd (x86). Run: caffeinated-probe <COMport> <tcpport>  e.g.  caffeinated-probe COM2 10001
//   caffeinated-probe --sim 10001   serves a steady demo field with no DLL/COM, to exercise Caffeinated EMC.

using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CaffeinatedProbe
{
    static class Native
    {
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32", SetLastError = true)]
        public static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetDllDirectory(string path);
    }

    static class Program
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateProbe(int com);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int HandleOnly(int h);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int HandleOutDouble(int h, out double v);

        static readonly string[] SearchDirs =
        {
            @"D:\EMC32\Application\Execute\Devices", @"C:\EMC32\Application\Execute\Devices",
            @"D:\EMC32\Application\Execute", @"C:\EMC32\Application\Execute",
            @"C:\Program Files (x86)\Rohde-Schwarz\EMC32\Application\Execute\Devices",
        };

        static IntPtr _dll;
        static int _handle;
        static bool _sim;
        static int _com = 2;
        static int _lastOpenTry = Environment.TickCount - 60000; // the first client after a start with no probe looks at once
        static string _serial = "";
        static CreateProbe _create;
        static HandleOnly _readSync, _zero, _remove;
        static HandleOutDouble _combined;

        static void Main(string[] args)
        {
            int com = 2, port = 10001;
            string forcedDll = null;
            foreach (var a in args)
            {
                if (a.Equals("--sim", StringComparison.OrdinalIgnoreCase)) _sim = true;
                else if (a.StartsWith("COM", StringComparison.OrdinalIgnoreCase)) int.TryParse(a.Substring(3), out com);
                else if (a.StartsWith("--dll=", StringComparison.OrdinalIgnoreCase)) forcedDll = a.Substring(6);
                else { int p; if (int.TryParse(a, out p)) port = p; }
            }

            _com = com;
            Console.WriteLine("caffeinated-probe - ETS field-probe bridge  (" +
                (_sim ? "SIMULATED probe" : "COM" + com) + " -> tcp://localhost:" + port + ")");

            if (_sim)
            {
                // no hardware: serve a steady demo field so the Caffeinated EMC side can be exercised
                _handle = 1;
                Console.WriteLine("simulated probe (READ? returns a demo field). No DLL, no COM port.");
                Serve(port);
                return;
            }

            string dllPath = Locate(forcedDll);
            if (dllPath == null) { Console.WriteLine("ETSProbe.dll not found. Pass --dll=<full path>."); return; }
            var dir = Path.GetDirectoryName(dllPath);
            Native.SetDllDirectory(dir);
            _dll = Native.LoadLibrary(dllPath);
            if (_dll == IntPtr.Zero)
            {
                Console.WriteLine("LoadLibrary failed (err " + Marshal.GetLastWin32Error() +
                                  "). ETSProbe.dll is 32-bit; this exe must be x86 (build.cmd targets x86).");
                return;
            }
            _create = Get<CreateProbe>("ETS_CreateProbe");
            _readSync = Get<HandleOnly>("ETS_ReadFieldSynchronous");
            _combined = Get<HandleOutDouble>("ETS_CombinedField");
            _zero = Get<HandleOnly>("ETS_ZeroProbe");
            _remove = Get<HandleOnly>("ETS_RemoveProbe");
            if (_create == null || _readSync == null || _combined == null)
            {
                Console.WriteLine("This ETSProbe.dll is missing expected exports - wrong DLL?");
                return;
            }

            _handle = OpenProbe(com);
            if (_handle <= 0)
                Console.WriteLine("WARNING: ETS_CreateProbe returned no handle (probe not on COM" + com +
                                  "?). Serving anyway; READ? answers NAN (no reading); the probe is looked for again when Caffeinated EMC connects.");
            else
                Console.WriteLine("probe handle " + _handle + " on COM" + com);

            Serve(port);

            if (_handle > 0 && _remove != null) SafeCall(delegate { return _remove(_handle); });
        }

        [HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        static int OpenProbe(int com) { try { return _create(com); } catch { return -1; } }

        static void Serve(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try { listener.Start(); }
            catch (Exception ex) { Console.WriteLine("Could not listen on port " + port + ": " + ex.Message); return; }
            Console.WriteLine("listening on localhost:" + port + "  -  point Caffeinated EMC at tcp://localhost:" + port);
            Console.WriteLine("Ctrl+C to stop.");

            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { break; }
                // No probe yet: look for it again now that a client has connected (Caffeinated EMC connects at the
                // start of a run) - switched on after caffeinated-probe started, it is found without a restart.
                // Not inside READ?: a create that waits on a silent port would make the read late, and
                // Caffeinated EMC would end the run on a bus fault where "no reading" was the honest answer. At
                // most every 30 s, so the reconnect after one slow answer is served at once.
                if (!_sim && _handle <= 0 && unchecked(Environment.TickCount - _lastOpenTry) > 30000)
                {
                    _lastOpenTry = Environment.TickCount;
                    _handle = OpenProbe(_com);
                    if (_handle > 0) Console.WriteLine("probe handle " + _handle + " on COM" + _com);
                }
                using (client)
                using (var stream = client.GetStream())
                {
                    var sb = new StringBuilder();
                    var one = new byte[1];
                    bool open = true;
                    while (open)
                    {
                        int n;
                        try { n = stream.Read(one, 0, 1); } catch { break; }
                        if (n == 0) break;
                        if (one[0] == (byte)'\n')
                        {
                            var reply = Handle(sb.ToString().Trim(), ref open);
                            sb.Length = 0;
                            if (reply != null)
                            {
                                var b = Encoding.ASCII.GetBytes(reply + "\n");
                                try { stream.Write(b, 0, b.Length); } catch { break; }
                            }
                        }
                        else if (one[0] != (byte)'\r') sb.Append((char)one[0]);
                    }
                }
            }
        }

        static string Handle(string cmd, ref bool open)
        {
            if (cmd.Length == 0) return null;
            var u = cmd.ToUpperInvariant();
            // a simulated probe says so in its identity: its steady ~9.8 V/m would otherwise "converge"
            // a 10 V/m calibration at the start level and record a table that under-tests by tens of dB
            if (u == "*IDN?") return _sim ? "ETS-Lindgren,HI-6005 SIMULATED,SIM,caffeinated-probe --sim"
                                          : "ETS-Lindgren,HI-6005," + _serial + ",ETSProbe";
            if (u.StartsWith("SYST:ERR")) return "0,\"No error\"";
            if (u == "QUIT" || u == "EXIT") { open = false; return null; }
            if (u == "ZERO" || u == "ZERO?")
            {
                if (_handle <= 0 || _zero == null) return "ERR: no probe";
                SafeCall(delegate { return _zero(_handle); });
                return "OK";
            }
            if (u == "READ?" || u == "MEAS?" || u == "FIELD?")
            {
                if (_sim) return (9.80 + 0.20 * Math.Sin(Environment.TickCount / 500.0))
                    .ToString("F3", CultureInfo.InvariantCulture); // steady ~9.8 V/m demo
                // No probe is NO READING: Caffeinated EMC reads NAN as "no reading" and never records it as a
                // field of zero (a 0.000 here went into points.csv for every point of a run with the
                // field at full level). The probe is looked for again when the next client connects.
                if (_handle <= 0) return "NAN";
                double v = ReadField();
                return double.IsNaN(v) || double.IsInfinity(v) ? "NAN" : v.ToString("F3", CultureInfo.InvariantCulture);
            }
            return "ERR: unknown command";
        }

        [HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        static double ReadField()
        {
            try
            {
                _readSync(_handle);              // trigger a synchronous read of all axes
                double v; _combined(_handle, out v); // combined magnitude, V/m
                return v;
            }
            catch { return double.NaN; }         // the SDK threw: that is no reading, not a field of zero
        }

        [HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        static void SafeCall(Func<int> call) { try { call(); } catch { } }

        static T Get<T>(string name) where T : class
        {
            IntPtr p = Native.GetProcAddress(_dll, name);
            return p == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        static string Locate(string forced)
        {
            if (!string.IsNullOrEmpty(forced) && File.Exists(forced)) return forced;
            string local = Path.Combine(Environment.CurrentDirectory, "ETSProbe.dll");
            if (File.Exists(local)) return local;
            foreach (var d in SearchDirs) { var p = Path.Combine(d, "ETSProbe.dll"); if (File.Exists(p)) return p; }
            return null;
        }
    }
}
