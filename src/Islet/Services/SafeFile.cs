using System.IO;
using System.Text;

namespace Islet
{
    /// <summary>
    /// Saving and reading Islet's own files so that a crash, a forced close or Windows shutting down
    /// in the middle of a save can never leave one empty or half-written.
    ///
    /// A save goes to a temporary file first, is flushed to the disk, and only then swapped in for
    /// the old one, which is kept beside it as a .bak. Reading falls back to that .bak when the file
    /// itself can't be read, and a file neither can read is moved aside rather than saved over.
    /// </summary>
    public static class SafeFile
    {
        public static void WriteAllText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";

            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
                File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(temp, path);
        }

        /// <summary>
        /// Reads and parses a file, or its .bak if the file itself can't be. Null when there's neither,
        /// or neither can be read; an unreadable file is then moved aside (named .unreadable-…) so the
        /// next save can't destroy what may still be recovered from it.
        /// </summary>
        public static T? Read<T>(string path, Func<string, T?> parse, string what) where T : class
        {
            foreach (var candidate in new[] { path, path + ".bak" })
            {
                if (!File.Exists(candidate))
                    continue;

                try
                {
                    string text = File.ReadAllText(candidate);

                    if (string.IsNullOrWhiteSpace(text))
                        throw new InvalidDataException("The file is empty");

                    if (parse(text) is T value)
                    {
                        if (candidate != path)
                            Log.Info($"Read {what} from its backup copy");

                        return value;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"Reading {what} ({Path.GetFileName(candidate)}) failed", ex);
                }
            }

            SetAside(path);
            return null;
        }

        static void SetAside(string path)
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    string aside = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
                    File.Move(path, aside);
                    Log.Info($"Kept the unreadable {Path.GetFileName(path)} aside as {Path.GetFileName(aside)}");
                }
            }
            catch
            {
            }
        }
    }
}
