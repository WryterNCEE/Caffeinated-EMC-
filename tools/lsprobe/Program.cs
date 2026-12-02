// lsprobe - SCPI-over-TCP bench terminal (LUMILOOP LSProbe TCP Server + any LAN/LXI gear)
//
// The LUMILOOP LSProbe is reached over SCPI/TCP, not a vendor DLL, so it needs no binary
// reverse-engineering (that's what probecheck is for, on the ETS/HI-6005 side). What it
// needs is: the server's host:port, and the field-strength query -- both from the LSProbe
// software config and SCPI manual. This tool confirms the connection, reads the identity,
// tries a few candidate field commands, and then drops into an interactive prompt so you
// can paste commands straight from the manual and watch the replies.
//
// Read-only spirit: a field probe is a PASSIVE receiver. Everything here is a SCPI query;
// don't type commands that change probe state unless you mean to. Nothing enables RF.
//
// Build: build.cmd    Run: lsprobe <host> <port> [--auto]
//   (--auto runs the connect + identity + candidate sweep and exits, skipping the prompt)

using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace LsProbe
{
    static class Program
    {
        static StringBuilder _log = new StringBuilder();
        static string _logPath;
        static NetworkStream _stream;

        // Candidate field-strength queries to try automatically. The LSProbe SCPI manual
        // is authoritative; these are just common shapes so you get a live answer fast.
        static readonly string[] FieldCandidates =
        {
            "READ?", "MEAS?", "MEASure?", "FETCh?",
            "MEASure:FIELD?", "READ:FIELD?", "MEAS:ALL?", "SENSe:DATA?",
        };

        static void Main(string[] args)
        {
            string host = args.Length > 0 ? args[0] : "localhost";
            int port = 0;
            for (int i = 1; i < args.Length; i++)
            {
                int tmp;
                if (int.TryParse(args[i], out tmp)) port = tmp; // only overwrite on a real number
            }
            bool auto = Array.Exists(args, a => a.Equals("--auto", StringComparison.OrdinalIgnoreCase));
            if (port == 0)
            {
                Console.WriteLine("usage: lsprobe <host> <port> [--auto]");
                Console.WriteLine("  the LSProbe TCP Server's address; often localhost and a fixed port (~10000).");
                return;
            }

            _logPath = Path.Combine(Environment.CurrentDirectory,
                "lsprobe_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");

            L("=== lsprobe - SCPI over TCP ===");
            L("time: " + DateTime.Now.ToString("u"));
            L("target: " + host + ":" + port);
            L("");

            TcpClient client = null;
            try
            {
                client = new TcpClient();
                client.NoDelay = true;
                L("Connecting ...");
                if (!client.ConnectAsync(host, port).Wait(5000) || !client.Connected)
                {
                    L("  FAILED: no connection within 5 s. Check the LSProbe TCP Server is running and the host:port.");
                    Done(); return;
                }
                _stream = client.GetStream();
                L("  connected.");
                L("");

                L("--- identity + error queue ---");
                L("*IDN?    -> " + Query("*IDN?"));
                L("SYST:ERR? -> " + Query("SYST:ERR?"));
                L("");

                L("--- candidate field-strength queries (manual is authoritative) ---");
                foreach (var q in FieldCandidates)
                {
                    string r = Query(q);
                    double val;
                    bool numeric = double.TryParse(FirstToken(r), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
                    L(string.Format("  {0,-18} -> {1}{2}", q, r, numeric ? "   <== numeric (" + val + ")" : ""));
                }
                L("");

                if (auto) { L("(--auto: skipping interactive prompt)"); Done(); return; }

                L("--- interactive: type a SCPI command, ENTER to send; blank line or 'quit' to exit ---");
                L("    (paste the field-strength query from the LSProbe manual here to confirm it)");
                while (true)
                {
                    Console.Write("SCPI> ");
                    string line = Console.ReadLine();
                    if (line == null) break;
                    line = line.Trim();
                    if (line.Length == 0 || line.Equals("quit", StringComparison.OrdinalIgnoreCase)) break;
                    _log.AppendLine("SCPI> " + line);
                    string reply = Query(line);
                    Console.WriteLine("  " + reply);
                    _log.AppendLine("  " + reply);
                    Flush();
                }
            }
            catch (Exception ex)
            {
                var root = ex is AggregateException && ex.InnerException != null ? ex.InnerException : ex;
                L("ERROR: " + root.Message);
            }
            finally
            {
                if (client != null) { try { client.Close(); } catch { } }
            }
            Done();
        }

        static string Query(string cmd)
        {
            try
            {
                byte[] tx = Encoding.ASCII.GetBytes(cmd + "\n");
                _stream.Write(tx, 0, tx.Length);
                _stream.ReadTimeout = 2000;
                var sb = new StringBuilder();
                byte[] one = new byte[1];
                while (true)
                {
                    int n = _stream.Read(one, 0, 1);
                    if (n == 0) break;
                    if (one[0] == (byte)'\n') break;
                    if (one[0] != (byte)'\r') sb.Append((char)one[0]);
                }
                return sb.ToString();
            }
            catch (IOException) { return "(no reply / timeout)"; }
            catch (Exception ex) { return "(error: " + ex.Message + ")"; }
        }

        static string FirstToken(string s)
        {
            s = (s ?? "").Trim();
            int i = s.IndexOfAny(new[] { ' ', ',', ';', '\t' });
            return i < 0 ? s : s.Substring(0, i);
        }

        static void L(string s) { Console.WriteLine(s); _log.AppendLine(s); Flush(); }
        static void Flush() { try { File.WriteAllText(_logPath, _log.ToString()); } catch { } }

        static void Done()
        {
            L("");
            L("Transcript: " + _logPath);
            L("Send it back (with the field query that returned a V/m number) to wire Caffeinated EMC's");
            L("LUMILOOP profile: transport tcp://" + "<host>:<port>, quirk fieldReadCommand=<that query>.");
            Flush();
        }
    }
}
