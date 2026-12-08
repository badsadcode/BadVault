using System.Text;
using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

/// <summary>A temp folder per test, deleted afterwards.</summary>
public abstract class TempDirTest : IDisposable
{
    protected readonly string Dir = Path.Combine(Path.GetTempPath(), "bv-tests-" + Guid.NewGuid().ToString("N"));
    protected TempDirTest() => Directory.CreateDirectory(Dir);
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
    protected string P(string name) => Path.Combine(Dir, name);
}

public class AtomicFileTests : TempDirTest
{
    [Fact]
    public void Creates_new_file()
    {
        AtomicFile.WriteAllText(P("a.md"), "hello");
        Assert.Equal("hello", File.ReadAllText(P("a.md")));
    }

    [Fact]
    public void Replaces_existing_file_and_leaves_no_temp_files()
    {
        File.WriteAllText(P("a.md"), "old");
        AtomicFile.WriteAllText(P("a.md"), "new");
        Assert.Equal("new", File.ReadAllText(P("a.md")));
        Assert.Single(Directory.GetFiles(Dir));
    }

    [Fact]
    public void Keeps_bom_when_asked_and_round_trips()
    {
        AtomicFile.WriteAllText(P("b.md"), "żółw ✓", new UTF8Encoding(true));
        var bytes = File.ReadAllBytes(P("b.md"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal("żółw ✓", AtomicFile.ReadAllText(P("b.md"), out bool bom));
        Assert.True(bom);
    }

    [Fact]
    public void No_bom_by_default()
    {
        AtomicFile.WriteAllText(P("c.md"), "x");
        Assert.Equal(new byte[] { (byte)'x' }, File.ReadAllBytes(P("c.md")));
    }

    [Fact]
    public void Failed_write_keeps_old_content_and_cleans_temp()
    {
        File.WriteAllText(P("d.md"), "precious");
        // Target is a directory path that can't be created: the write must fail without touching anything.
        Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllText(Path.Combine(P("d.md"), "child.md"), "x"));
        Assert.Equal("precious", File.ReadAllText(P("d.md")));
        Assert.Single(Directory.GetFiles(Dir));
    }

    [Fact]
    public void Temp_files_are_recognisable()
    {
        Assert.True(AtomicFile.IsTempFile(@"C:\v\.~bv-note.md.abc.tmp"));
        Assert.False(AtomicFile.IsTempFile(@"C:\v\note.md"));
    }
}

public class SnapshotStoreTests : TempDirTest
{
    private DateTime _now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
    private SnapshotStore Store() => new(P("history")) { UtcNow = () => _now };

    [Fact]
    public void Takes_and_lists_newest_first()
    {
        var s = Store();
        string file = P("note.md");
        Assert.True(s.Take(file, "v1", "save"));
        _now = _now.AddMinutes(11);
        Assert.True(s.Take(file, "v2", "save"));
        var list = s.List(file);
        Assert.Equal(2, list.Count);
        Assert.Equal("v2", s.Read(list[0]));
        Assert.Equal("v1", s.Read(list[1]));
        Assert.Equal("Before save", list[0].ReasonText);
    }

    [Fact]
    public void Routine_saves_are_throttled_but_forced_ones_are_not()
    {
        var s = Store();
        string file = P("note.md");
        Assert.True(s.Take(file, "v1", "save"));
        _now = _now.AddMinutes(1);
        Assert.False(s.Take(file, "v2", "save"));
        Assert.True(s.Take(file, "v3", "external", force: true));
        Assert.Equal(2, s.List(file).Count);
    }

    [Fact]
    public void Identical_content_is_not_stored_twice()
    {
        var s = Store();
        string file = P("note.md");
        s.Take(file, "same", "save");
        _now = _now.AddHours(1);
        Assert.False(s.Take(file, "same", "external", force: true));
        Assert.Single(s.List(file));
    }

    [Fact]
    public void Paths_differing_only_in_case_share_history()
    {
        var s = Store();
        s.Take(P("Note.md"), "v1", "save");
        Assert.Single(s.List(P("NOTE.md")));
    }

    [Fact]
    public void Prunes_to_max_count_and_age_but_always_keeps_newest()
    {
        var s = Store();
        s.MaxPerFile = 3;
        string file = P("note.md");
        for (int i = 0; i < 6; i++) { s.Take(file, "v" + i, "save"); _now = _now.AddMinutes(11); }
        var list = s.List(file);
        Assert.Equal(3, list.Count);
        Assert.Equal("v5", s.Read(list[0]));

        _now = _now.AddDays(400);
        s.Take(file, "fresh", "save");
        var after = s.List(file);
        Assert.Single(after);
        Assert.Equal("fresh", s.Read(after[0]));
    }

    [Fact]
    public void History_follows_a_rename()
    {
        var s = Store();
        s.Take(P("old.md"), "v1", "save");
        s.Move(P("old.md"), P("new.md"));
        Assert.Empty(s.List(P("old.md")));
        Assert.Single(s.List(P("new.md")));
    }

    [Fact]
    public void Skips_oversized_files()
    {
        var s = Store();
        s.MaxFileBytes = 10;
        Assert.False(s.Take(P("big.md"), new string('x', 11), "save"));
    }
}

public class DraftStoreTests : TempDirTest
{
    [Fact]
    public void Write_list_delete()
    {
        var d = new DraftStore(P("drafts"));
        var file = P("note.md");
        d.Write(new Draft(file, DateTime.UtcNow, null, "unsaved ✓"));
        Assert.True(d.Exists(file));
        var all = d.All();
        Assert.Single(all);
        Assert.Equal("unsaved ✓", all[0].Text);
        Assert.Equal(Path.GetFullPath(file), Path.GetFullPath(all[0].Path));
        d.Delete(file);
        Assert.Empty(d.All());
    }

    [Fact]
    public void Corrupt_drafts_are_skipped_not_fatal()
    {
        var d = new DraftStore(P("drafts"));
        Directory.CreateDirectory(P("drafts"));
        File.WriteAllText(Path.Combine(P("drafts"), "junk.json"), "{not json");
        d.Write(new Draft(P("ok.md"), DateTime.UtcNow, null, "fine"));
        Assert.Single(d.All());
    }

    [Fact]
    public void Missing_folder_means_no_drafts()
    {
        Assert.Empty(new DraftStore(P("nope")).All());
    }
}

public class LineDiffTests
{
    private static string Render(IReadOnlyList<DiffLine> d) =>
        string.Join("|", d.Select(l => (l.Kind switch { DiffKind.Added => "+", DiffKind.Removed => "-", _ => " " }) + l.Text));

    [Fact]
    public void Identical_texts_are_all_same()
    {
        var d = LineDiff.Compute("a\nb\nc", "a\nb\nc");
        Assert.All(d, l => Assert.Equal(DiffKind.Same, l.Kind));
        Assert.Equal(3, d.Count);
    }

    [Fact]
    public void Insert_delete_and_change()
    {
        var d = LineDiff.Compute("a\nb\nc\nd", "a\nc\nX\nd\ne");
        Assert.Equal(" a|-b| c|+X| d|+e", Render(d));
        Assert.Equal((2, 1), LineDiff.Stats(d));
    }

    [Fact]
    public void Line_numbers_point_into_each_version()
    {
        var d = LineDiff.Compute("a\nb", "z\na\nb");
        Assert.Equal(new DiffLine(DiffKind.Added, "z", 0, 1), d[0]);
        Assert.Equal(new DiffLine(DiffKind.Same, "a", 1, 2), d[1]);
        Assert.Equal(new DiffLine(DiffKind.Same, "b", 2, 3), d[2]);
    }

    [Fact]
    public void Handles_empty_sides_and_crlf()
    {
        Assert.Equal("+x|+y", Render(LineDiff.Compute(Array.Empty<string>(), new[] { "x", "y" })));
        Assert.Equal("-x", Render(LineDiff.Compute(new[] { "x" }, Array.Empty<string>())));
        Assert.All(LineDiff.Compute("a\r\nb", "a\nb"), l => Assert.Equal(DiffKind.Same, l.Kind));
    }

    [Fact]
    public void Applying_the_diff_reproduces_both_versions()
    {
        var rng = new Random(42);
        for (int round = 0; round < 200; round++)
        {
            var a = Enumerable.Range(0, rng.Next(0, 40)).Select(_ => "l" + rng.Next(0, 8)).ToArray();
            var b = Enumerable.Range(0, rng.Next(0, 40)).Select(_ => "l" + rng.Next(0, 8)).ToArray();
            var d = LineDiff.Compute(a, b);
            Assert.Equal(a, d.Where(l => l.Kind != DiffKind.Added).Select(l => l.Text).ToArray());
            Assert.Equal(b, d.Where(l => l.Kind != DiffKind.Removed).Select(l => l.Text).ToArray());
        }
    }

    [Fact]
    public void Minimal_for_simple_cases()
    {
        // One changed line in the middle of a big file must not turn into a giant rewrite.
        var a = Enumerable.Range(0, 5000).Select(i => "line " + i).ToArray();
        var b = (string[])a.Clone();
        b[2500] = "changed";
        var (added, removed) = LineDiff.Stats(LineDiff.Compute(a, b));
        Assert.Equal((1, 1), (added, removed));
    }

    [Fact]
    public void Huge_rewrites_fall_back_instead_of_hanging()
    {
        var a = Enumerable.Range(0, 20000).Select(i => "a" + i).ToArray();
        var b = Enumerable.Range(0, 20000).Select(i => "b" + i).ToArray();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d = LineDiff.Compute(a, b);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Equal(a, d.Where(l => l.Kind != DiffKind.Added).Select(l => l.Text).ToArray());
        Assert.Equal(b, d.Where(l => l.Kind != DiffKind.Removed).Select(l => l.Text).ToArray());
    }
}
