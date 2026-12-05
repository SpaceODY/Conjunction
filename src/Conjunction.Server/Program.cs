using System;
using System.Collections.Concurrent;
using System.Threading;

namespace Conjunction.Server
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            string dataDir = "data"; int port = -1;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--data" && i + 1 < args.Length) dataDir = args[++i];
                else if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i]);
                else if (args[i] == "--help" || args[i] == "-h")
                {
                    Console.WriteLine("ConjunctionServer [--data <folder>] [--port <udp port>]\nSettings: <folder>/config.json. Commands while running: players, vessels, remove <n>, clone <n>, nudge <n>, reset-reference, stop");
                    return 0;
                }
            }

            var host = new ServerHost(dataDir);
            host.Log = line => Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line);
            if (!host.Start(port)) return 1;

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
                    commands.Enqueue(line.Trim().ToLowerInvariant());
                }
            }) { IsBackground = true };
            input.Start();

            // Commands can also arrive through a file (used by automated tests, and handy when the server has no console):
            // lines appended to <data>/commands.txt are run in order; what they print also goes to <data>/command-output.txt.
            string cmdFile = System.IO.Path.Combine(dataDir, "commands.txt"), outFile = System.IO.Path.Combine(dataDir, "command-output.txt");
            try { System.IO.File.Delete(cmdFile); System.IO.File.WriteAllText(outFile, ""); } catch (Exception) { }
            int fileLines = 0; long nextFilePoll = 0;
            Action<string> say = line => { Console.WriteLine(line); try { System.IO.File.AppendAllText(outFile, line + "\n"); } catch (Exception) { } };
            var plainLog = host.Log;
            host.Log = line => { plainLog(line); try { System.IO.File.AppendAllText(outFile, line + "\n"); } catch (Exception) { } };

            while (running)
            {
                host.Tick();
                if (Environment.TickCount64 >= nextFilePoll)
                {
                    nextFilePoll = Environment.TickCount64 + 500;
                    try
                    {
                        if (System.IO.File.Exists(cmdFile))
                        {
                            var lines = System.IO.File.ReadAllLines(cmdFile);
                            for (; fileLines < lines.Length; fileLines++) commands.Enqueue(lines[fileLines].Trim().ToLowerInvariant());
                        }
                    }
                    catch (System.IO.IOException) { }
                }
                string cmd;
                while (commands.TryDequeue(out cmd))
                {
                    if (cmd.Length > 0) say("> " + cmd);
                    if (cmd == "stop" || cmd == "exit" || cmd == "quit") running = false;
                    else if (cmd == "players") { int n = 0; foreach (var p in host.DescribePlayers()) { say("  " + p); n++; } say("  " + n + " online"); }
                    else if (cmd == "reset-reference") host.ResetReference();
                    else if (cmd == "vessels") { int n = 0; foreach (var v in host.DescribeVessels()) { say("  " + v); n++; } say("  " + n + " vessels"); }
                    else if (cmd.StartsWith("nation "))
                    {
                        // nation <player> <nation>: move a player to an existing nation (names are matched case-insensitively)
                        var parts = cmd.Split(new[] { ' ' }, 3);
                        say(parts.Length < 3 ? "  nation <player> <nation>" : "  " + (host.JoinNation(parts[1], parts[2], null, null, true) ?? "moved"));
                    }
                    else if (cmd == "kerbals") { int n = 0; foreach (var k in host.KerbalLines()) { say("  " + k); n++; } say("  " + n + " astronauts, " + host.KerbalRefusals + " refused reports"); }
                    else if (cmd == "race-reset") say("  " + host.RaceReset() + " nations reset, board cleared");
                    else if (cmd == "backup") say("  " + (host.Backup() ?? "backup FAILED"));
                    else if (cmd == "repairs") say("  digests " + host.Digests + ", repairs " + host.Repairs);
                    else if (cmd == "wipe-vessels") say("  removed " + host.AdminRemoveAll() + " vessels");
                    else if (cmd.StartsWith("clone ") || cmd.StartsWith("nudge ") || cmd.StartsWith("remove "))
                    {
                        int number;
                        if (!int.TryParse(cmd.Substring(cmd.IndexOf(' ') + 1), out number)) say("Give the number from 'vessels', e.g. " + cmd.Split(' ')[0] + " 1");
                        else if (cmd.StartsWith("clone ")) host.DebugClone(number);
                        else if (cmd.StartsWith("nudge ")) host.DebugNudge(number);
                        else host.AdminRemove(number);
                    }
                    else if (cmd.Length > 0) say("Commands: players, vessels, nation <player> <nation>, remove <n>, backup, repairs, race-reset, wipe-vessels, kerbals, clone <n>, nudge <n>, reset-reference, stop");
                }
                Thread.Sleep(2);
            }
            host.Stop();
            Console.WriteLine("Server stopped.");
            stopped.Set();
            return 0;
        }
    }
}
