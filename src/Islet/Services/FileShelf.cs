using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Islet
{
    /// <summary>
    /// Files parked on the island to drag somewhere else later.
    ///
    /// The shelf keeps paths, not copies, so parking a file costs nothing and a file
    /// moved or deleted elsewhere simply drops off. Only things that weren't files to
    /// begin with (an image or a link dragged from a web page) are saved, into the
    /// shelf's own folder, and those copies are deleted again when they leave the shelf.
    ///
    /// Screenshots put themselves here, so they also leave by themselves: after a day, or
    /// sooner to make room. What you dropped stays until you remove it.
    /// </summary>
    public sealed class FileShelf
    {
        public const int MaxItems = 20;

        /// <summary>How long a caught screenshot stays.</summary>
        public static readonly TimeSpan ScreenshotsKept = TimeSpan.FromHours(24);

        sealed record SavedItem(string Path, DateTime? CaughtAt);

        readonly string folder;
        readonly string? screenshotsFolder;
        readonly Func<DateTime> now;
        readonly List<string> items = new();

        // When each caught screenshot landed, in UTC; anything not in here was dropped by hand
        readonly Dictionary<string, DateTime> caught = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="screenshotsFolder">Tells screenshots apart in lists saved before they were marked.</param>
        public FileShelf(string folder, string? screenshotsFolder = null, Func<DateTime>? utcNow = null)
        {
            this.folder = folder;
            this.screenshotsFolder = screenshotsFolder;
            now = utcNow ?? (() => DateTime.UtcNow);
            Load();
        }

        /// <summary>Where the shelf's own copies go.</summary>
        public string OwnFolder => Path.Combine(folder, "Shelf");

        string ListPath => Path.Combine(folder, "shelf.json");

        /// <summary>Newest last.</summary>
        public IReadOnlyList<string> Items => items;

        public event Action? Changed;

        /// <summary>Adds what exists and isn't already there; once it's full the oldest screenshots go, then the oldest files.</summary>
        /// <param name="screenshot">Caught rather than dropped by hand: it never pushes out a dropped file.</param>
        /// <returns>The paths that were added.</returns>
        public IReadOnlyList<string> Add(IEnumerable<string> paths, bool screenshot = false)
        {
            var added = new List<string>();
            bool kept = false;

            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                    continue;

                string full = Path.GetFullPath(path);

                if (items.Any(p => SamePath(p, full)))
                {
                    // A caught screenshot dropped here by hand is one to keep
                    if (!screenshot)
                        kept |= caught.Remove(full);

                    continue;
                }

                if (screenshot)
                    caught[full] = now();
                else
                    caught.Remove(full);

                items.Add(full);
                added.Add(full);
            }

            while (items.Count > MaxItems)
            {
                // With only dropped files there, a new screenshot is the one that goes
                int oldest = Math.Max(0, items.FindIndex(caught.ContainsKey));
                added.Remove(items[oldest]);
                Forget(items[oldest]);
                items.RemoveAt(oldest);
            }

            if (added.Count > 0 || kept)
                SaveAndNotify();

            return added;
        }

        public void Remove(string path)
        {
            int index = items.FindIndex(p => SamePath(p, path));

            if (index < 0)
                return;

            Forget(items[index]);
            items.RemoveAt(index);
            SaveAndNotify();
        }

        public void Clear()
        {
            if (items.Count == 0)
                return;

            foreach (var path in items)
                Forget(path);

            items.Clear();
            SaveAndNotify();
        }

        /// <summary>Drops old screenshots, and files that were moved or deleted since they were parked.</summary>
        public bool Prune() => Drop(p => Expired(p) || !File.Exists(p) && !Directory.Exists(p));

        /// <summary>Drops only old screenshots, without touching the disk to look for the files.</summary>
        public bool PruneScreenshots() => Drop(Expired);

        bool Expired(string path) => caught.TryGetValue(path, out var at) && now() - at >= ScreenshotsKept;

        bool Drop(Predicate<string> gone)
        {
            int removed = items.RemoveAll(gone);

            if (removed > 0)
                SaveAndNotify();

            return removed > 0;
        }

        /// <summary>Saves something that isn't a file yet (an image, a link) into the shelf's folder.</summary>
        /// <returns>Its new path.</returns>
        public string SaveOwn(string fileName, Action<Stream> write)
        {
            Directory.CreateDirectory(OwnFolder);
            string path = UniquePath(OwnFolder, fileName);

            using (var stream = File.Create(path))
                write(stream);

            return path;
        }

        public bool IsOwn(string path) =>
            Path.GetFullPath(path).StartsWith(Path.GetFullPath(OwnFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        /// <summary>"name.png", then "name (2).png", and so on.</summary>
        public static string UniquePath(string directory, string fileName)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                fileName = fileName.Replace(c, '_');

            string name = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            string path = Path.Combine(directory, fileName);

            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(directory, $"{name} ({n}){extension}");

            return path;
        }

        // The shelf's own copies go when they leave it; your files are never touched
        void Forget(string path)
        {
            try
            {
                if (IsOwn(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // In use somewhere; it's only a leftover copy
            }
        }

        static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        void Load()
        {
            try
            {
                if (File.Exists(ListPath) && JsonNode.Parse(File.ReadAllText(ListPath)) is JsonArray saved)
                    foreach (var node in saved)
                        LoadItem(node);
            }
            catch
            {
            }

            items.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
        }

        void LoadItem(JsonNode? node)
        {
            // Older lists are plain paths
            if (node is JsonValue value)
            {
                string path = value.GetValue<string>();
                items.Add(path);

                if (screenshotsFolder != null && string.Equals(Path.GetDirectoryName(path), screenshotsFolder, StringComparison.OrdinalIgnoreCase))
                    caught[path] = File.GetCreationTimeUtc(path);
            }
            else if (node.Deserialize<SavedItem>() is { Path: not null } item)
            {
                items.Add(item.Path);

                if (item.CaughtAt is DateTime at)
                    caught[item.Path] = at;
            }
        }

        void SaveAndNotify()
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(ListPath, JsonSerializer.Serialize(items.Select(p => new SavedItem(p, caught.TryGetValue(p, out var at) ? at : null))));
            }
            catch
            {
            }

            Changed?.Invoke();
        }
    }
}
