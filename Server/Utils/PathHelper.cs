namespace Server
{
    /// <summary>
    /// Makes data-driven file paths work on case-sensitive file systems (Linux).
    /// Database and script content was authored on Windows: it uses '\' separators and
    /// file names whose case does not always match the files on disk (e.g. "D2001" vs "d2001.map").
    /// </summary>
    public static class PathHelper
    {
        private static readonly bool IsWindowsFileSystem = Path.DirectorySeparatorChar == '\\';

        /// <summary>
        /// On Windows returns <paramref name="path"/> unchanged. Elsewhere converts '\' to '/'
        /// and, when the exact path does not exist, matches each segment case-insensitively
        /// against existing entries. Segments with no match are kept as given, so the result is
        /// still usable for creating new files.
        /// </summary>
        public static string Resolve(string path)
        {
            if (IsWindowsFileSystem || string.IsNullOrEmpty(path)) return path;

            path = path.Replace('\\', '/');

            if (File.Exists(path) || Directory.Exists(path)) return path;

            bool rooted = path.StartsWith('/');
            string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            string current = rooted ? "/" : string.Empty;

            foreach (string part in parts)
            {
                string candidate = current.Length == 0 ? part : Path.Combine(current, part);

                if (part != "." && part != ".." && !File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    string searchDir = current.Length == 0 ? "." : current;

                    if (Directory.Exists(searchDir))
                    {
                        string match = Directory.EnumerateFileSystemEntries(searchDir)
                            .FirstOrDefault(e => string.Equals(Path.GetFileName(e), part, StringComparison.OrdinalIgnoreCase));

                        if (match != null)
                            candidate = current.Length == 0 ? Path.GetFileName(match) : Path.Combine(current, Path.GetFileName(match));
                    }
                }

                current = candidate;
            }

            return current;
        }
    }
}
