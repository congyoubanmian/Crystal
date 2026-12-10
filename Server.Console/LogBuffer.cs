namespace Server.ConsoleHost
{
    /// <summary>
    /// Keeps the most recent log lines in memory so the web admin panel can show them.
    /// </summary>
    internal static class LogBuffer
    {
        private const int Capacity = 1000;
        private static readonly object Sync = new();
        private static readonly Queue<LogLine> Lines = new();
        private static long _nextId = 1;

        public static void Add(string channel, string text)
        {
            lock (Sync)
            {
                Lines.Enqueue(new LogLine(_nextId++, channel, text.TrimEnd('\r', '\n')));
                while (Lines.Count > Capacity) Lines.Dequeue();
            }
        }

        public static LogLine[] Since(long afterId)
        {
            lock (Sync)
            {
                return Lines.Where(l => l.Id > afterId).ToArray();
            }
        }
    }

    internal sealed record LogLine(long Id, string Channel, string Text);
}
