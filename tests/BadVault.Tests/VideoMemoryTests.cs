using BadVault.Services.Video;
using Xunit;

namespace BadVault.Tests;

public class VideoMemoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bv-videomem-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_dir, "video.json");
    private static readonly DateTime T = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Carries_on_where_it_stopped_and_remembers_it_after_a_restart()
    {
        var m = new VideoMemory(File);
        m.Note(@"D:\v\talk.mp4", 754, 2400, T);
        m.Save();
        Assert.Equal(754, new VideoMemory(File).ResumeAt(@"d:\V\TALK.mp4"));
        Assert.Equal(0, new VideoMemory(File).ResumeAt(@"D:\v\other.mp4"));
    }

    [Theory]
    [InlineData(2390, 2400, true)]   // ten seconds of credits left
    [InlineData(2300, 2400, false)]
    [InlineData(7.7, 8, true)]       // a short one: 5% of it
    [InlineData(6, 8, false)]
    [InlineData(0, 0, false)]        // no length known
    public void Finished_is_near_the_end(double at, double length, bool finished) => Assert.Equal(finished, VideoMemory.IsFinished(at, length));

    [Fact]
    public void Finished_and_barely_started_videos_start_over()
    {
        var m = new VideoMemory(File);
        m.Note("a.mp4", 2395, 2400, T);
        m.Note("b.mp4", 3, 2400, T);
        Assert.Equal(0, m.ResumeAt("a.mp4"));
        Assert.Equal(0, m.ResumeAt("b.mp4"));
        Assert.Equal("Watched", VideoMemory.Left(m.Find("a.mp4")!));
        Assert.Equal(1, VideoMemory.Progress(m.Find("a.mp4")!));
        Assert.Equal("", VideoMemory.Left(m.Find("b.mp4")!));
    }

    [Theory]
    [InlineData(600, 2400, "30 min left")]
    [InlineData(2370, 2400, "under a minute left")]
    [InlineData(60, 7800, "2 h 9 min left")]
    public void Says_how_much_is_left(double at, double length, string left) =>
        Assert.Equal(left, VideoMemory.Left(new VideoMemory.Entry { Position = at, Duration = length }));

    [Fact]
    public void Recent_is_last_watched_first_and_old_ones_go()
    {
        var m = new VideoMemory(File);
        for (int i = 0; i < VideoMemory.MaxEntries + 5; i++) m.Note($"v{i}.mp4", 100, 1000, T.AddMinutes(i));
        var recent = m.Recent().ToList();
        Assert.Equal(VideoMemory.MaxEntries, recent.Count);
        Assert.Equal($"v{VideoMemory.MaxEntries + 4}.mp4", recent[0].Path);
        Assert.Null(m.Find("v0.mp4"));
    }

    [Fact]
    public void Follows_renamed_files_and_folders_and_forgets_deleted_ones()
    {
        var m = new VideoMemory(File);
        m.Note(@"D:\Talks\one.mp4", 100, 1000, T);
        m.Note(@"D:\Talks\Sub\two.mp4", 200, 1000, T);
        m.Note(@"D:\Talks2\three.mp4", 300, 1000, T);
        m.Moved(@"D:\Talks", @"D:\Lectures");
        Assert.Equal(100, m.ResumeAt(@"D:\Lectures\one.mp4"));
        Assert.Equal(200, m.ResumeAt(@"D:\Lectures\Sub\two.mp4"));
        Assert.Equal(300, m.ResumeAt(@"D:\Talks2\three.mp4")); // only a name that starts the same
        m.Moved(@"D:\Lectures\one.mp4", @"D:\Lectures\1.mp4");
        Assert.Equal(100, m.ResumeAt(@"D:\Lectures\1.mp4"));
        m.Forget(@"D:\Lectures");
        Assert.Single(m.Recent());
    }

    [Fact]
    public void A_damaged_file_starts_fresh()
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File, "{ not json");
        var m = new VideoMemory(File);
        Assert.Empty(m.Recent());
        m.Note("a.mp4", 100, 1000, T);
        m.Save();
        Assert.Equal(100, new VideoMemory(File).ResumeAt("a.mp4"));
    }

    [Fact]
    public void Next_in_folder_goes_in_the_order_explorer_shows()
    {
        string[] files = [@"D:\c\Part 10.mp4", @"D:\c\notes.md", @"D:\c\Part 2.mkv", @"D:\c\Part 1.mp4", @"D:\c\cover.jpg"];
        Assert.Equal(@"D:\c\Part 2.mkv", VideoMemory.Neighbour(@"D:\c\Part 1.mp4", files, 1));
        Assert.Equal(@"D:\c\Part 10.mp4", VideoMemory.Neighbour(@"D:\c\Part 2.mkv", files, 1));
        Assert.Null(VideoMemory.Neighbour(@"D:\c\Part 10.mp4", files, 1));
        Assert.Equal(@"D:\c\Part 1.mp4", VideoMemory.Neighbour(@"D:\c\part 2.MKV", files, -1));
        Assert.Null(VideoMemory.Neighbour(@"D:\c\gone.mp4", files, 1));
    }

    [Theory]
    [InlineData("Part 2", "Part 10", -1)]
    [InlineData("a", "B", -1)]
    [InlineData("ep01", "ep1x", -1)]
    [InlineData("x007", "x7", -1)]  // same number: the name decides, the same way every time
    [InlineData("same", "same", 0)]
    public void Natural_order(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(VideoMemory.NaturalOrder.Instance.Compare(a, b)));
}
