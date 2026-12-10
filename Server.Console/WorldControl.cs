using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>Serializes "stop the world, do something, start it again" operations from the admin panel.</summary>
    internal static class WorldControl
    {
        private static readonly object RestartLock = new();
        private static int _busy;

        /// <summary>
        /// Set when a config file was saved but settings were not reloaded yet. On shutdown the host
        /// reloads settings first, so Settings.Save() does not overwrite the edited Setup.ini.
        /// </summary>
        public static volatile bool ConfigsChangedOnDisk;

        /// <returns>false if another restart is already running.</returns>
        public static bool TryRestart(string reason, Action whileStopped)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return false;
            try
            {
                lock (RestartLock)
                {
                    MessageQueue.Instance.Enqueue($"网页管理端：{reason}，正在重启游戏世界…");
                    try
                    {
                        Envir.Main.Stop();
                        whileStopped();
                    }
                    catch (Exception ex)
                    {
                        MessageQueue.Instance.Enqueue(ex);
                        throw;
                    }
                    finally
                    {
                        Envir.Main.Start();
                    }
                }
                return true;
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }
    }
}
