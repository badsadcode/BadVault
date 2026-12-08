using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

public class TextPatchTests
{
    [Theory]
    [InlineData("hello world", "hello brave world")]
    [InlineData("abc", "abc")]
    [InlineData("", "new")]
    [InlineData("old", "")]
    [InlineData("- [ ] a\r\n- [ ] b\r\n", "- [ ] a\r\n- [x] b\r\n")]
    [InlineData("line\r\nnext", "line\nnext")]
    [InlineData("x😀y", "x😃y")]
    [InlineData("aaaa", "aaaaa")]
    public void Applying_the_patch_gives_the_new_text(string before, string after)
    {
        var p = TextPatch.Between(before, after);
        Assert.Equal(after, p.ApplyTo(before));
        Assert.Equal(before == after, p.IsEmpty);
    }

    [Fact]
    public void Only_the_changed_span_is_replaced()
    {
        var p = TextPatch.Between("## Tasks\n- [ ] one\n- [ ] two\n", "## Tasks\n- [x] one\n- [ ] two\n");
        Assert.Equal(new TextPatch(12, 1, "x"), p);
    }

    [Fact]
    public void Surrogate_pairs_are_never_split()
    {
        var p = TextPatch.Between("x😀y", "x😃y");
        Assert.False(char.IsLowSurrogate("x😀y"[p.Offset]));
        Assert.Equal(2, p.RemoveLength);
    }
}
