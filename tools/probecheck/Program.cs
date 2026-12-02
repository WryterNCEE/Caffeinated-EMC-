// probecheck - ETS-Lindgren field-probe SDK binding discovery (HI-6005 on this bench)
//
// EMC32 does not talk raw serial to the HI-6005: Hi6005.dll -> FldProbe.dll ->
// ETSProbe.dll, the ETS-Lindgren "Probe DLL" vendor SDK, which owns the serial/fiber
// protocol and exposes a clean C API (ETS_CreateProbe, ETS_ReadFieldSynchronous,
// ETS_ZeroProbe, ...). Caffeinated EMC wants to load that same DLL and P/Invoke it -- exactly
// how it already loads visa32.dll. This tool nails down the binding on the real DLL
// (and, with --call, the real probe) so the driver is written to fact, not guesswork.
//
// SAFE BY DEFAULT: a plain run only LOADS the DLL, resolves its exports, and reads
// file metadata -- it makes NO native calls into the SDK and never touches the probe.
// The experimental live-read discovery (which guesses call signatures and could crash)
// runs ONLY when you pass --call, and even then it turns RF nothing on: a field probe
// is a passive receiver. Do not run while EMC32 has the probe open on the same port.
//
// Build: build.cmd  (in-box .NET Framework 4.x compiler, zero install)
// Run:   probecheck                 -> safe survey, writes probecheck_*.txt
//        probecheck --call COM2     -> also attempt a guarded live field read

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace ProbeCheck
{
    static class Native
    {
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32", SetLastError = true)]
        public static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetDllDirectory(string path);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool FreeLibrary(IntPtr module);
    }

    static class Program
    {
        static readonly StringBuilder Report = new StringBuilder();
        static string _reportPath;

        // The full ETS_ export set observed in ETSProbe.dll (299 KB, Borland C++).
        static readonly string[] Exports =
        {
            "ETS_CreateProbe", "ETS_RemoveProbe", "ETS_FindProbeHandleGivenName",
            "ETS_ReadFieldSynchronous", "ETS_Field", "ETS_CombinedField", "ETS_CalculateField",
            "ETS_InitiateReadField", "ETS_IsOperationComplete",
            "ETS_ZeroProbe", "ETS_SetRange", "ETS_QueryRange", "ETS_SetUnits", "ETS_GetUnitsString",
            "ETS_Model", "ETS_SerialNumber", "ETS_Firmware", "ETS_Version", "ETS_CalibrationDate",
            "ETS_ProbeName", "ETS_ProbeStatus", "ETS_QueryRange",
            "ETS_ReadString", "ETS_WriteString", "ETS_ReadStringSynchronous",
            "ETS_LastProbeResponse", "ETS_GetProbeResponses", "ETS_GetErrorDescription",
            "ETS_AxisEnable", "ETS_AxisEnableStatus", "ETS_FindPeakedAxis",
            "ETS_Battery", "ETS_TemperatureC", "ETS_LaserCurrent", "ETS_LaserTemperature",
            "ETS_Gain", "ETS_SupplyVoltage",
            "ETS_LoadCorrectionFactors", "ETS_UseFileCoefficients", "ETS_WriteCoefficientsToProbe",
        };

        // Common EMC32 install locations for the SDK (the DLL string itself referenced
        // D:\EMC32\Application\Execute\Devices\FldProbe.dll).
        static readonly string[] SearchDirs =
        {
            @"D:\EMC32\Application\Execute\Devices",
            @"C:\EMC32\Application\Execute\Devices",
            @"D:\EMC32\Application\Execute",
            @"C:\EMC32\Application\Execute",
            @"C:\Program Files (x86)\Rohde-Schwarz\EMC32\Application\Execute\Devices",
            @"C:\Program Files\Rohde-Schwarz\EMC32\Application\Execute\Devices",
        };

        static void L(string s) { Console.WriteLine(s); Report.AppendLine(s); Flush(); }
        static void Flush() { try { File.WriteAllText(_reportPath, Report.ToString()); } catch { } }

        static void Main(string[] args)
        {
            _reportPath = Path.Combine(Environment.CurrentDirectory,
                "probecheck_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");

            bool doCall = false;
            string comPort = "COM2";
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--call", StringComparison.OrdinalIgnoreCase)) doCall = true;
                else if (args[i].StartsWith("COM", StringComparison.OrdinalIgnoreCase)) comPort = args[i];
                else if (args[i].StartsWith("--dll=", StringComparison.OrdinalIgnoreCase)) _forcedDll = args[i].Substring(6);
            }

            L("=== probecheck - ETSProbe.dll binding discovery ===");
            L("time: " + DateTime.Now.ToString("u"));
            L("mode: " + (doCall ? "SURVEY + guarded live call (--call " + comPort + ")" : "SURVEY ONLY (safe - no SDK calls)"));
            L("");

            string dllPath = Locate();
            if (dllPath == null)
            {
                L("RESULT: ETSProbe.dll not found. Pass --dll=<full path> or copy it next to this exe.");
                L("        (EMC32 keeps it under ...\\Application\\Execute\\Devices\\)");
                Done();
                return;
            }

            string dir = Path.GetDirectoryName(dllPath);
            Native.SetDllDirectory(dir); // let the SDK's own dependencies resolve from its folder
            ReportMetadata(dir);

            L("Loading " + dllPath + " ...");
            IntPtr h = Native.LoadLibrary(dllPath);
            if (h == IntPtr.Zero)
            {
                L("  FAILED: LoadLibrary error " + Marshal.GetLastWin32Error() +
                  " (a 32-bit SDK will not load into this 64-bit process - see note below).");
                L("");
                L("NOTE: ETSProbe.dll is a Borland C++ DLL and is almost certainly 32-bit.");
                L("      Rebuild this tool for x86 (build.cmd already targets x86) and rerun.");
                Done();
                return;
            }
            L("  loaded OK (handle 0x" + h.ToInt64().ToString("X") + ")");
            L("");

            L("--- Export resolution (which SDK entry points are present) ---");
            int found = 0;
            foreach (var name in Exports)
            {
                IntPtr p = Native.GetProcAddress(h, name);
                bool ok = p != IntPtr.Zero;
                if (ok) found++;
                L(string.Format("  {0,-32} {1}", name, ok ? "present" : "MISSING"));
            }
            L("");
            L(found + " of " + Exports.Length + " expected exports present.");
            L(found > 20
                ? "=> This is the ETS-Lindgren Probe SDK. Caffeinated EMC can P/Invoke it (dynamic load, like VISA)."
                : "=> Unexpectedly few exports - confirm this is the right ETSProbe.dll.");
            L("");

            if (doCall) TryLiveRead(h, comPort);
            else L("(Run again with  --call " + comPort + "  to attempt a live field read once the probe is plugged in.)");

            Native.FreeLibrary(h);
            Done();
        }

        static string _forcedDll;

        static string Locate()
        {
            if (!string.IsNullOrEmpty(_forcedDll) && File.Exists(_forcedDll)) return _forcedDll;
            string local = Path.Combine(Environment.CurrentDirectory, "ETSProbe.dll");
            if (File.Exists(local)) return local;
            foreach (var d in SearchDirs)
            {
                string p = Path.Combine(d, "ETSProbe.dll");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        static void ReportMetadata(string dir)
        {
            L("--- SDK files (version info) ---");
            foreach (var name in new[] { "ETSProbe.dll", "Hi6005.dll", "FldProbe.dll", "EtsiApps.chm" })
            {
                string p = Path.Combine(dir, name);
                if (!File.Exists(p)) { L("  " + name + " : not in this folder"); continue; }
                try
                {
                    if (name.EndsWith(".chm"))
                        L("  " + name + " : present  <-- SDK help; COPY THIS BACK, it documents the call signatures");
                    else
                    {
                        var fi = FileVersionInfo.GetVersionInfo(p);
                        L(string.Format("  {0} : v{1}  {2}", name,
                            string.IsNullOrEmpty(fi.FileVersion) ? "?" : fi.FileVersion,
                            fi.CompanyName));
                    }
                }
                catch (Exception ex) { L("  " + name + " : " + ex.Message); }
            }
            L("");
        }

        // ---- Guarded live-read discovery (experimental; only with --call) ----------
        // Signatures are unknown until the .chm/SDK confirms them, so we try a small
        // curated set, each behind a corrupted-state-exception guard, flushing the
        // report before every attempt so even a hard crash names the last thing tried.

        // CONFIRMED against ETSProbe.dll v1.3.5.0 (2026-07-10): the SDK is __stdcall,
        // ETS_CreateProbe(int) returns a handle, ETS_ReadFieldSynchronous(int) returns
        // a status. Value-returning-double guesses corrupt the stack -> uncatchable
        // StackOverflow, so field values are read ONLY via stack-safe out-parameters.
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int S_CreateInt(int comPort);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int S_HandleOnly(int handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int S_IntOutDouble(int handle, out double v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int S_IntIntOutDouble(int handle, int axis, out double v);

        static void TryLiveRead(IntPtr h, string comPort)
        {
            L("--- EXPERIMENTAL live-read (guarded signature attempts) ---");
            L("A field probe is a passive receiver; this reads only. If the tool dies here,");
            L("the report's last 'TRYING' line names the signature to strike off the list.");
            L("");

            int com = 2;
            string digits = comPort.ToUpperInvariant().Replace("COM", "");
            int.TryParse(digits, out com);

            int finalCom = com;

            // ETS_CreateProbe(int COM) [stdcall] -> handle  (CONFIRMED on v1.3.5.0)
            int handle = TryInt("ETS_CreateProbe(int COM=" + com + ") [stdcall]",
                delegate { S_CreateInt d = Get<S_CreateInt>(h, "ETS_CreateProbe"); return d == null ? int.MinValue : d(finalCom); });
            if (handle <= 0)
            {
                L("  (no usable handle - with no probe on the port the SDK may still return one;");
                L("   a negative/zero return here means the CreateProbe arg layout differs.)");
                return;
            }
            L("  -> probe handle " + handle);
            int hnd = handle;

            // ETS_ReadFieldSynchronous(int handle) [stdcall] -> status  (CONFIRMED)
            TryInt("ETS_ReadFieldSynchronous(handle) [stdcall] -> status",
                delegate { S_HandleOnly d = Get<S_HandleOnly>(h, "ETS_ReadFieldSynchronous"); return d == null ? int.MinValue : d(hnd); });

            // field values via stack-safe out-parameters (value-return guesses overflow the stack)
            TryOut("ETS_CombinedField(handle, out double) [stdcall]", h, "ETS_CombinedField", hnd);
            TryOut("ETS_Battery(handle, out double) [stdcall]", h, "ETS_Battery", hnd);

            S_IntIntOutDouble axis = Get<S_IntIntOutDouble>(h, "ETS_Field");
            if (axis != null)
            {
                L("TRYING: ETS_Field(handle, axis=0, out double) [stdcall]"); Flush();
                try { double v; int rc = axis(hnd, 0, out v); L("  returned " + rc + ", axis0=" + v.ToString("F3")); }
                catch (Exception ex) { L("  EXCEPTION: " + ex.GetType().Name + " " + ex.Message); }
            }

            S_HandleOnly remove = Get<S_HandleOnly>(h, "ETS_RemoveProbe");
            if (remove != null) { L("TRYING: ETS_RemoveProbe(handle)"); Flush(); try { remove(hnd); } catch { } }
        }

        [HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        static void TryOut(string desc, IntPtr h, string name, int handle)
        {
            S_IntOutDouble d = Get<S_IntOutDouble>(h, name);
            if (d == null) { L("  " + name + ": not present"); return; }
            L("TRYING: " + desc); Flush();
            try { double v; int rc = d(handle, out v); L("  returned " + rc + ", value=" + v.ToString("F3")); }
            catch (Exception ex) { L("  EXCEPTION: " + ex.GetType().Name + " " + ex.Message); }
        }

        static T Get<T>(IntPtr h, string name) where T : class
        {
            IntPtr p = Native.GetProcAddress(h, name);
            return p == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        [HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        static int TryInt(string desc, Func<int> call)
        {
            L("TRYING: " + desc); Flush();
            try { int r = call(); L("  returned " + r); return r; }
            catch (Exception ex) { L("  EXCEPTION: " + ex.GetType().Name + " " + ex.Message); return int.MinValue; }
        }

        [HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        static void TryDbl(string desc, Func<double> call)
        {
            L("TRYING: " + desc); Flush();
            try { double r = call(); L("  returned " + (double.IsNaN(r) ? "(no export)" : r.ToString("F3") + " V/m")); }
            catch (Exception ex) { L("  EXCEPTION: " + ex.GetType().Name + " " + ex.Message); }
        }

        static void Done()
        {
            L("");
            L("Report written to: " + _reportPath);
            L("Send it back (plus EtsiApps.chm if present) to finalize the Caffeinated EMC HI-6005 driver.");
            Flush();
        }
    }
}
