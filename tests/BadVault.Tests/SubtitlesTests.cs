using System.Globalization;
using System.Text;
using BadVault.Services.Video;
using Xunit;

namespace BadVault.Tests;

public class SubtitlesTests
{
    [Fact]
    public void Reads_subrip_with_italics_tags_and_two_lines()
    {
        var cues = Subtitles.Parse("1\r\n00:00:01,000 --> 00:00:03,500\r\n<i>Hello</i>\r\n\r\n2\r\n00:01:02,250 --> 00:01:04,000 X1:10\r\n<font color=\"red\">Two</font>\r\n  lines &amp; more \r\n\r\n3\r\n00:00:05,000 --> 00:00:04,000\r\nbackwards: skipped\r\n");
        Assert.Equal(2, cues.Count);
        Assert.Equal(new SubtitleCue(1, 3.5, "Hello", true), cues[0]);
        Assert.Equal(new SubtitleCue(62.25, 64, "Two\nlines & more"), cues[1]);
    }

    [Fact]
    public void Reads_webvtt_without_hours_and_with_cue_settings()
    {
        var cues = Subtitles.Parse("WEBVTT\n\nNOTE a comment\n\nintro\n00:01.000 --> 00:03.000 align:start position:10%\n<v Tom>Hi there\n\n01:00:00.000 --> 01:00:02.000\nLate\n");
        Assert.Equal(new[] { 1.0, 3600 }, cues.Select(c => c.Start));
        Assert.Equal("Hi there", cues[0].Text);
    }

    [Fact]
    public void Reads_substation_with_its_own_field_order()
    {
        var cues = Subtitles.Parse("[Script Info]\nTitle: x\n\n[V4+ Styles]\nFormat: Name, Fontname\nStyle: Default,Arial\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:01.50,0:00:03.00,Default,,0,0,0,,{\\i1}Slanted{\\i0}\\Nsecond, with a comma\nComment: 0,0:00:04.00,0:00:05.00,Default,,0,0,0,,not shown\n");
        Assert.Equal(new SubtitleCue(1.5, 3, "Slanted\nsecond, with a comma", true), Assert.Single(cues));
    }

    [Fact]
    public void Reads_old_polish_files_and_utf8_and_utf16()
    {
        string text = "1\n00:00:01,000 --> 00:00:02,000\nZażółć gęślą jaźń\n";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
            Assert.Equal(text, Subtitles.Decode(Encoding.GetEncoding(1250).GetBytes(text)));
            Assert.Equal(text, Subtitles.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray()));
            Assert.Equal(text, Subtitles.Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray()));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData(0.99, null)]
    [InlineData(1, "a")]
    [InlineData(2.5, "a\nb")]   // two at once: both, the earlier on top
    [InlineData(3, "b")]        // a cue ends where it ends
    [InlineData(7, null)]
    public void Finds_what_to_show(double at, string? text)
    {
        var cues = new List<SubtitleCue> { new(1, 3, "a"), new(2, 4, "b"), new(8, 9, "c") };
        Assert.Equal(text, Subtitles.At(cues, at)?.Text);
    }

    [Theory]
    [InlineData("12:34", 754.0)]
    [InlineData("01:02:03,5", 3723.5)]
    [InlineData("0:00:01.25", 1.25)]
    [InlineData("nonsense", null)]
    [InlineData("1:2:3:4", null)]
    public void Reads_times(string s, double? seconds) => Assert.Equal(seconds, Subtitles.Time(s));

    [Fact]
    public void Finds_the_files_next_to_a_video_own_language_first()
    {
        string[] files = [@"D:\v\talk.mp4", @"D:\v\talk.en.srt", @"D:\v\talk.srt", @"D:\v\talk.pl.vtt", @"D:\v\talking.srt", @"D:\v\other.srt", @"D:\v\talk.txt"];
        Assert.Equal(new[] { @"D:\v\talk.pl.vtt", @"D:\v\talk.srt", @"D:\v\talk.en.srt" }, Subtitles.NextTo(@"D:\v\talk.mp4", files, "pl"));
        Assert.Equal(@"D:\v\talk.srt", Subtitles.NextTo(@"D:\v\talk.mp4", files, "de")[0]);
    }
}
