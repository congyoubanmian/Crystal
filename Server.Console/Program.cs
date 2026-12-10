using System.Reflection;
using System.Runtime.InteropServices;
using log4net;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Headless server host for Linux (and Windows) without the WinForms UI.
    /// Loads the database, starts the game world, and shuts down cleanly on SIGINT/SIGTERM.
    /// </summary>
    internal static class Program
    {
        private static readonly ManualResetEventSlim ShutdownRequested = new(false);

        private static int Main(string[] args)
        {
            Packet.IsServer = true;

            // Run relative to the executable so Configs/, Envir/, Maps/ etc. resolve as on Windows.
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);

            var logRepository = LogManager.GetRepository(Assembly.GetEntryAssembly());
            log4net.Config.XmlConfigurator.Configure(logRepository, new FileInfo("log4net.config"));

            using var sigInt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
            using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);

            var logPump = new Thread(PumpLogs) { IsBackground = true, Name = "ConsoleLogPump" };
            logPump.Start();

            try
            {
                Settings.Load();

                if (!Envir.Edit.LoadDB())
                {
                    Console.Error.WriteLine("Failed to load the database (Server.MirDB). Check that the database files are next to the executable.");
                    FlushLogs();
                    return 1;
                }

                Envir.Main.Start();
                Console.WriteLine($"Server started on {Settings.IPAddress}:{Settings.Port}. Press Ctrl+C to stop.");

                var adminWeb = AdminWeb.Start(args);
                var gameWeb = GameWeb.Start(args);

                ShutdownRequested.Wait();

                Console.WriteLine("Stopping server, saving data...");
                gameWeb?.StopAsync().GetAwaiter().GetResult();
                adminWeb?.StopAsync().GetAwaiter().GetResult();
                Envir.Main.Stop();
                // Config files edited in the web panel but not applied yet: read them first so
                // Settings.Save() writes the edited values instead of the stale in-memory ones.
                if (WorldControl.ConfigsChangedOnDisk) Settings.ReloadFromDisk();
                Settings.Save();
                FlushLogs();
                Console.WriteLine("Server stopped.");
                return 0;
            }
            catch (Exception ex)
            {
                Logger.GetLogger().Error(ex);
                Console.Error.WriteLine(ex);
                FlushLogs();
                return 1;
            }
        }

        private static void OnSignal(PosixSignalContext context)
        {
            // Keep the process alive until Envir has stopped and saved.
            context.Cancel = true;
            ShutdownRequested.Set();
        }

        private static void PumpLogs()
        {
            while (true)
            {
                FlushLogs();
                Thread.Sleep(200);
            }
        }

        private static void FlushLogs()
        {
            var queue = MessageQueue.Instance;
            while (queue.MessageLog.TryDequeue(out var msg))
            {
                Console.Write(msg);
                LogBuffer.Add("server", msg);
            }
            while (queue.ChatLog.TryDequeue(out var msg))
            {
                Console.Write("[Chat] " + msg);
                LogBuffer.Add("chat", msg);
            }
            while (queue.DebugLog.TryDequeue(out var msg)) LogBuffer.Add("debug", msg); // also written to Logs/Debug by log4net
        }
    }
}
