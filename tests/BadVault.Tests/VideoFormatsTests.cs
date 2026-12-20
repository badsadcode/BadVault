using BadVault.Services.Video;
using Xunit;

namespace BadVault.Tests;

public class VideoFormatsTests
{
    [Theory]
    [InlineData("talk.mp4", true)]
    [InlineData(@"D:\Films\A.Day.MKV", true)]
    [InlineData("app.ts", false)]   // TypeScript, not television
    [InlineData("song.mp3", false)]
    [InlineData("mp4", false)]
    public void Knows_videos_by_their_extension(string path, bool video) => Assert.Equal(video, VideoFormats.IsVideo(path));

    [Theory]
    [InlineData("HEVC", "HEVC (H.265)")]
    [InlineData("hvc1", "HEVC (H.265)")]
    [InlineData("{31637661-0000-0010-8000-00AA00389B71}", "a format Windows doesn't know")]
    [InlineData("", "an unknown format")]
    [InlineData(null, "an unknown format")]
    [InlineData("MJPG", "MJPG")]
    public void Formats_have_names_people_know(string? subtype, string name) => Assert.Equal(name, VideoFormats.FriendlyName(subtype));

    [Fact]
    public void A_missing_decoder_says_what_would_help()
    {
        Assert.Contains("HEVC Video Extensions", VideoFormats.CantShow("HEVC"));
        Assert.DoesNotContain("Store", VideoFormats.CantShow("MJPG"));
    }

    [Theory]
    [InlineData(3840, 2160, 320, 180, 320, 180)]     // big video, small panel: drawn small
    [InlineData(640, 360, 1920, 1080, 640, 360)]     // never bigger than the video
    [InlineData(720, 1280, 320, 358, 202, 358)]      // upright: the height decides
    [InlineData(1280, 720, 0, 0, 1280, 720)]         // no size yet
    [InlineData(641, 361, 641, 361, 640, 360)]       // even numbers
    [InlineData(4000, 10, 40, 40, 40, 2)]            // never nothing
    public void Frames_are_drawn_at_the_size_they_have_on_screen(int w, int h, double sw, double sh, int dw, int dh) =>
        Assert.Equal((dw, dh), VideoFormats.DrawSize(w, h, sw, sh));
}
