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
                    Console.WriteLine("ConjunctionServer [--data <folder>] [--port <udp port>]\nSettings: <folder>/config.json. Web admin: http://127.0.0.1:7655/ (AdminBind / AdminPort in config.json).\n" + Commands.Help);
                    return 0;
                }
            }

            var host = new ServerHost(dataDir);
            host.Log = line => { Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line); WebAdmin.AddLog(line); };
            if (!host.Start(port)) return 1;

            // M10 web admin: its own TCP port, this machine only unless config.json says otherwise (webadmin.md).
            WebAdmin admin = null;
            if (host.Config.AdminEnabled)
            {
                string fresh = WebAdmin.PreparePassword(host);
                admin = new WebAdmin(host);
                if (admin.Start() && fresh != null)
                    // Console only: never into the log ring, command-output.txt or the web page.
                    Console.WriteLine("\n  Web admin password (shown once): " + fresh + "\n  Change it on the page's Settings tab or with: admin-password <new>\n");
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
            Action<string> say = line => { Console.WriteLine(line); try { System.IO.File.AppendAllText(outFile, line + "\n"); } catch (Exception) { } };
            var plainLog = host.Log;
            host.Log = line => { plainLog(line); try { System.IO.File.AppendAllText(outFile, line + "\n"); } catch (Exception) { } };

            while (running)
            {
                host.Tick();
                if (admin != null) { admin.RunPending(); if (admin.StopRequested) running = false; }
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
            Console.WriteLine("Server stopped.");
            stopped.Set();
            return 0;
        }
    }
}
