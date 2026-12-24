using BadVault.Services.Sketch;
using Xunit;

namespace BadVault.Tests;

public class PictureLinksTests
{
    private const string Note = "# Hi\r\n![[a.png]] and ![[pics/a.png|300]]\r\n`![[code.png]]`\r\n```\r\n![[fenced.png]]\r\n```\r\n" +
                                "[link](a.png) ![x](pics/My%20pic.png \"title\") ![](<b c.png>) [[a.png]]\r\n![[ last.png ]]";

    [Fact]
    public void Finds_pictures_in_order_but_not_links_or_code()
    {
        var found = PictureLinks.Find(Note);
        Assert.Equal(new[] { "a.png", "pics/a.png", "pics/My%20pic.png", "b c.png", " last.png " }, found.Select(f => f.Target));
        Assert.All(found, f => Assert.Equal(f.Target, Note.Substring(f.Offset, f.Target.Length)));
    }

    [Fact]
    public void A_new_name_keeps_the_folder_and_the_way_it_is_written()
    {
        var names = PictureLinks.Find(Note).Select(f => f.WithName("a b (sketch).png")).ToArray();
        Assert.Equal(new[] { "a b (sketch).png", "pics/a b (sketch).png", "pics/a%20b%20%28sketch%29.png", "a b (sketch).png", "a b (sketch).png" }, names);
    }

    [Fact]
    public void Nothing_in_an_empty_note() => Assert.Empty(PictureLinks.Find(""));

    [Fact]
    public void The_copy_goes_next_to_the_picture_with_a_free_name()
    {
        string dir = Directory.CreateTempSubdirectory("bv-pic-").FullName;
        try
        {
            string photo = Path.Combine(dir, "photo.jpg");
            Assert.Equal(Path.Combine(dir, "photo (sketch).png"), PictureLinks.CopyPath(photo));
            File.WriteAllText(Path.Combine(dir, "photo (sketch).png"), "");
            Assert.Equal(Path.Combine(dir, "photo (sketch) 2.png"), PictureLinks.CopyPath(photo));
        }
        finally { Directory.Delete(dir, true); }
    }
}
