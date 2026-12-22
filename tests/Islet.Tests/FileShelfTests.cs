using System.IO;

namespace Islet.Tests
{
    public sealed class FileShelfTests : IDisposable
    {
        readonly string root = Path.Combine(Path.GetTempPath(), "IsletShelfTests", Guid.NewGuid().ToString("N"));

        public FileShelfTests() => Directory.CreateDirectory(root);

        public void Dispose()
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }

        string NewFile(string name)
        {
            string path = Path.Combine(root, name);
            File.WriteAllText(path, name);
            return path;
        }

        [Fact]
        public void AddsOnlyNewFilesThatExist()
        {
            var shelf = new FileShelf(Path.Combine(root, "app"));
            string a = NewFile("a.txt");

            var added = shelf.Add(new[] { a, a.ToUpperInvariant(), Path.Combine(root, "missing.txt") });

            Assert.Single(added);
            Assert.Single(shelf.Items);
            Assert.Empty(shelf.Add(new[] { a }));
        }

        [Fact]
        public void KeepsTheNewestWhenFull()
        {
            var shelf = new FileShelf(Path.Combine(root, "app"));
            var files = Enumerable.Range(0, FileShelf.MaxItems + 3).Select(i => NewFile($"{i}.txt")).ToList();

            shelf.Add(files);

            Assert.Equal(FileShelf.MaxItems, shelf.Items.Count);
            Assert.Equal(files[^1], shelf.Items[^1]);
            Assert.DoesNotContain(files[0], shelf.Items);
        }

        [Fact]
        public void RemembersBetweenRunsAndForgetsMovedFiles()
        {
            string app = Path.Combine(root, "app");
            string a = NewFile("a.txt"), b = NewFile("b.txt");

            new FileShelf(app).Add(new[] { a, b });
            File.Delete(a);

            var reopened = new FileShelf(app);

            Assert.Equal(new[] { b }, reopened.Items);
        }

        [Fact]
        public void RemovingNeverDeletesYourFiles()
        {
            var shelf = new FileShelf(Path.Combine(root, "app"));
            string a = NewFile("a.txt");

            shelf.Add(new[] { a });
            shelf.Remove(a);

            Assert.Empty(shelf.Items);
            Assert.True(File.Exists(a));
        }

        [Fact]
        public void ItsOwnCopiesGoWhenTheyLeave()
        {
            var shelf = new FileShelf(Path.Combine(root, "app"));
            string saved = shelf.SaveOwn("link.url", s => s.WriteByte(1));

            Assert.True(shelf.IsOwn(saved));
            shelf.Add(new[] { saved });
            shelf.Clear();

            Assert.False(File.Exists(saved));
        }

        [Fact]
        public void ScreenshotsReplaceScreenshotsNeverDroppedFiles()
        {
            var shelf = new FileShelf(Path.Combine(root, "app"));
            string note = shelf.SaveOwn("note.txt", s => s.WriteByte(1));
            shelf.Add(new[] { note });

            var shots = Enumerable.Range(0, FileShelf.MaxItems).Select(i => NewFile($"{i}.png")).ToList();

            foreach (var shot in shots)
                shelf.Add(new[] { shot }, screenshot: true);

            Assert.Equal(FileShelf.MaxItems, shelf.Items.Count);
            Assert.Contains(note, shelf.Items);
            Assert.True(File.Exists(note));
            Assert.DoesNotContain(shots[0], shelf.Items);
            Assert.True(File.Exists(shots[0]));

            // A dropped file takes a screenshot's place too
            string dropped = NewFile("dropped.txt");
            shelf.Add(new[] { dropped });
            Assert.Contains(note, shelf.Items);
            Assert.DoesNotContain(shots[1], shelf.Items);
        }

        [Fact]
        public void AScreenshotIsTurnedAwayWhenDroppedFilesFillTheShelf()
        {
            var shelf = new FileShelf(Path.Combine(root, "app"));
            var files = Enumerable.Range(0, FileShelf.MaxItems).Select(i => NewFile($"{i}.txt")).ToList();
            shelf.Add(files);

            Assert.Empty(shelf.Add(new[] { NewFile("shot.png") }, screenshot: true));
            Assert.Equal(files, shelf.Items);
        }

        [Fact]
        public void ScreenshotsLeaveAfterADayEvenAcrossRuns()
        {
            var time = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            string app = Path.Combine(root, "app");
            string shot = NewFile("shot.png"), wanted = NewFile("wanted.png"), file = NewFile("a.txt");

            var shelf = new FileShelf(app, utcNow: () => time);
            shelf.Add(new[] { shot, wanted }, screenshot: true);
            shelf.Add(new[] { file });

            // Dropped by hand after being caught: kept
            shelf.Add(new[] { wanted });

            var reopened = new FileShelf(app, utcNow: () => time);
            time += FileShelf.ScreenshotsKept - TimeSpan.FromMinutes(1);
            Assert.False(reopened.PruneScreenshots());

            time += TimeSpan.FromMinutes(1);
            Assert.True(reopened.PruneScreenshots());
            Assert.Equal(new[] { wanted, file }, reopened.Items);
            Assert.True(File.Exists(shot));
        }

        [Fact]
        public void ListsFromOlderVersionsKeepFilesAndExpireScreenshots()
        {
            string app = Path.Combine(root, "app"), shots = Path.Combine(root, "Screenshots");
            Directory.CreateDirectory(app);
            Directory.CreateDirectory(shots);
            string shot = NewFile(Path.Combine("Screenshots", "shot.png")), file = NewFile("a.txt");
            File.WriteAllText(Path.Combine(app, "shelf.json"), System.Text.Json.JsonSerializer.Serialize(new[] { shot, file }));

            var shelf = new FileShelf(app, shots, () => DateTime.UtcNow.AddDays(2));

            Assert.Equal(new[] { shot, file }, shelf.Items);
            Assert.True(shelf.Prune());
            Assert.Equal(new[] { file }, shelf.Items);
        }

        [Fact]
        public void SameNamesGetNumbered()
        {
            NewFile("photo.png");

            Assert.Equal(Path.Combine(root, "photo (2).png"), FileShelf.UniquePath(root, "photo.png"));
            Assert.Equal(Path.Combine(root, "a_b.txt"), FileShelf.UniquePath(root, "a/b.txt"));
        }
    }
}
