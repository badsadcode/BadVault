using BadVault.Services.Video;
using Xunit;

namespace BadVault.Tests;

public class TimeLinkTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "bv-vault");
    private static string In(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact]
    public void Videos_in_the_vault_are_linked_relative_to_the_note()
    {
        Assert.Equal("talk.mp4#t=754", TimeLink.Href(In("talk.mp4"), In("Note.md"), Root, 754.9));
        Assert.Equal("../Videos/C%23%20intro%20%281%29.mp4#t=0", TimeLink.Href(In("Videos", "C# intro (1).mp4"), In("Notes", "a.md"), Root, -1));
    }

    [Fact]
    public void Videos_elsewhere_get_a_full_address()
    {
        string video = Path.Combine(Path.GetTempPath(), "bv-films", "C# (1).mp4");
        string href = TimeLink.Href(video, In("Note.md"), Root, 5);
        Assert.StartsWith("file://", href);
        Assert.EndsWith("C%23%20%281%29.mp4#t=5", href);
        Assert.Equal(video, new Uri(href).LocalPath);
        Assert.StartsWith("file://", TimeLink.Href(video, In("Note.md"), null, 5)); // no vault open
    }

    [Theory]
    [InlineData("t=754", 754.0)]
    [InlineData("#t=754.5", 754.5)]
    [InlineData("t=12:34", 754.0)]
    [InlineData("t=1:00:01", 3601.0)]
    [InlineData("t=10,20", 10.0)]
    [InlineData("track=2&t=npt:7", 7.0)]
    [InlineData("tasks", null)]
    [InlineData("t=", null)]
    [InlineData("t=soon", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Reads_the_moment(string? fragment, double? seconds) => Assert.Equal(seconds, TimeLink.Seconds(fragment));

    [Theory]
    [InlineData("talk.mp4", "12:34", "talk 12.34.png")]
    [InlineData("C# [part 1] a|b.mp4", "1:02:03", "C part 1 a b 1.02.03.png")]
    [InlineData("#.mp4", "0:01", "Video 0.01.png")]
    public void Pictures_get_names_that_work_in_links(string video, string time, string name) =>
        Assert.Equal(name, TimeLink.PictureName(video, time));
}
