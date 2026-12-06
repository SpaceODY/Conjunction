using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Conjunction.Server
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            string dataDir = null; int port = -1; bool selftest = false; int waitPid = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--data" && i + 1 < args.Length) dataDir = args[++i];
                else if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i]);
                else if (args[i] == "--selftest") selftest = true;
                else if (args[i] == "--version") { Console.WriteLine(Shared.Protocol.ModVersion); return 0; }
                else if (args[i] == "--wait-pid" && i + 1 < args.Length) int.TryParse(args[++i], out waitPid);
                else if (args[i] == "--help" || args[i] == "-h")
                {
                    Console.WriteLine("ConjunctionServer [--data <folder>] [--port <udp port>]\nData folder: data/servers/main next to this program unless --data is given; settings in its config.json. Web admin: http://127.0.0.1:7655/ (AdminBind / AdminPort in config.json).\n" + Commands.Help);
                    return 0;
                }
            }

            // Data lives next to the program in data/servers/main (DataFolder; data from older versions is copied once).
            dataDir = DataFolder.Resolve(dataDir, s => Console.WriteLine(s));
            { string warn = DataFolder.TempWarning(dataDir); if (warn != null) Console.WriteLine(warn); }

            // Upgrade (Updater): the new build first proves it can read (and, when its format is newer, upgrade) a COPY of this
            // data folder, then replaces the old one. The live folder is not touched until the new build really starts.
            if (selftest)
            {
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "conjunction-selftest-" + Guid.NewGuid().ToString("N"));
                try
                {
                    DataVersion.CopyData(dataDir, tmp);
                    var test = new ServerHost(tmp, line => Console.WriteLine("  " + line));
                    Console.WriteLine("selftest ok " + Shared.Protocol.ModVersion + " data format " + DataVersion.Current); return 0;
                }
                catch (Exception e) { Console.WriteLine("selftest failed: " + e.Message); return 2; }
                finally { try { System.IO.Directory.Delete(tmp, true); } catch (Exception) { } }
            }
            if (args.Length > 0 && Array.IndexOf(args, "--data-format") >= 0) { Console.WriteLine(DataVersion.Current); return 0; }
            if (waitPid > 0)
                try { using (var old = System.Diagnostics.Process.GetProcessById(waitPid)) old.WaitForExit(60000); } catch (ArgumentException) { /* already gone */ }

            Action<string> early = line => Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line);
            // A just-installed upgrade runs on trial: if an earlier start of it never confirmed (crash, hang), the old file goes back.
            string exe = Updater.ExePath;
            if (Updater.SingleFile && Updater.BeginTrial(dataDir, exe, early)) return Updater.Restart();
            ServerHost host;
            try { host = new ServerHost(dataDir, early); }
            catch (DataVersion.NewerDataException e) { early("REFUSED: " + e.Message); return 3; }
            catch (Exception e)
            {
                early("ERROR: the data folder could not be opened: " + e.Message);
                if (Updater.SingleFile && Updater.FailTrial(dataDir, exe, early, "the new build could not open the data")) return Updater.Restart();
                return 1;
            }
            host.Log = line => { Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line); WebAdmin.AddLog(line); };
            host.Log("Data folder: " + System.IO.Path.GetFullPath(dataDir));
            long trialEnds = System.IO.File.Exists(System.IO.Path.Combine(dataDir, Updater.PendingFile)) ? Environment.TickCount64 + 60000 : 0;
            if (!host.Start(port))
            {
                if (Updater.SingleFile && Updater.FailTrial(dataDir, exe, host.Log, "the new build could not start")) return Updater.Restart();
                return 1;
            }

            // M10 web admin: its own TCP port, this machine only unless config.json says otherwise (webadmin.md).
            WebAdmin admin = null;
            if (host.Config.AdminEnabled)
            {
                string fresh = WebAdmin.PreparePassword(host);
                admin = new WebAdmin(host);
                if (admin.Start() && fresh != null) Console.WriteLine(Environment.NewLine + "  " + fresh + Environment.NewLine);
            }

            bool running = true;
            var commands = new ConcurrentQueue<string>();
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; running = false; };
            // Closing the console window (or taskkill) must still save: stop the loop and wait for the final flush.
            var stopped = new ManualResetEventSlim(false);
            AppDomain.CurrentDomain.ProcessExit += (s, e) => { running = false; stopped.Wait(3000); };
            var input = new Thread(() =>
            {
                while (true)
                {
                    string line;
                    try { line = Console.ReadLine(); } catch (Exception) { return; }
                    if (line == null) return; // no console attached (service / docker): keep running
                    commands.Enqueue(line.Trim());
                }
            }) { IsBackground = true };
            input.Start();

            // Commands can also arrive through a file (used by automated tests, and handy when the server has no console):
            // lines appended to <data>/commands.txt are run in order; what they print also goes to <data>/command-output.txt.
            string cmdFile = System.IO.Path.Combine(dataDir, "commands.txt"), outFile = System.IO.Path.Combine(dataDir, "command-output.txt");
            try { System.IO.File.Delete(cmdFile); System.IO.File.WriteAllText(outFile, ""); } catch (Exception) { }
            int fileLines = 0; long nextFilePoll = 0;
            Action<string> say = line => { line = ServerHost.CleanLog(line); Console.WriteLine(line); try { System.IO.File.AppendAllText(outFile, line + "\n"); } catch (Exception) { } };
            var plainLog = host.Log;
            host.Log = line => { plainLog(line); try { System.IO.File.AppendAllText(outFile, line + "\n"); } catch (Exception) { } };

            while (running)
            {
                host.Tick();
                if (trialEnds > 0 && Environment.TickCount64 >= trialEnds) { trialEnds = 0; Updater.ConfirmTrial(dataDir, host.Log); }
                if (admin != null) { admin.RunPending(); if (admin.StopRequested || admin.RestartRequested) running = false; }
                if (Environment.TickCount64 >= nextFilePoll)
                {
                    nextFilePoll = Environment.TickCount64 + 500;
                    try
                    {
                        if (System.IO.File.Exists(cmdFile))
                        {
                            var lines = System.IO.File.ReadAllLines(cmdFile);
                            for (; fileLines < lines.Length; fileLines++) commands.Enqueue(lines[fileLines].Trim());
                        }
                    }
                    catch (System.IO.IOException) { }
                }
                string cmd;
                while (commands.TryDequeue(out cmd))
                {
                    if (cmd.Length == 0) continue;
                    // never echo a password into the log file
                    say("> " + (cmd.StartsWith("admin-password", StringComparison.OrdinalIgnoreCase) ? "admin-password ****" : cmd));
                    if (!Commands.Run(host, cmd, say)) running = false;
                }
                Thread.Sleep(2);
            }
            if (admin != null) { admin.RunPending(); admin.Stop(); }
            host.Stop();
            if (Updater.RestoreAfterStop)
                try { string r = DataVersion.PrepareRollback(dataDir); if (r != null) Console.WriteLine(r); }
                catch (Exception e) { Console.WriteLine("ERROR putting the pre-upgrade data back (" + e.Message + "): copy the newest upgrade-backups folder over the data folder by hand before starting."); }
            Console.WriteLine("Server stopped.");
            int code = 0;
            if (admin != null && admin.RestartRequested)
                try { code = Updater.Restart(); Console.WriteLine(code == 75 ? "Exit 75: the service manager starts the new build." : "Started the new build."); }
                catch (Exception e) { Console.WriteLine("Could not start the new build (" + e.Message + "): start it by hand."); }
            stopped.Set();
            return code;
        }
    }
}
