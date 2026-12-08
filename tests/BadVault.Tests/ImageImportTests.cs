using System.IO;
using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

public class ImageImportTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "bv-img-" + Guid.NewGuid().ToString("N"));
    private string Vault => Path.Combine(_temp, "Vault");

    public ImageImportTests()
    {
        Directory.CreateDirectory(Path.Combine(Vault, "Ideas"));
        Directory.CreateDirectory(Path.Combine(_temp, "Downloads"));
    }

    public void Dispose() => Directory.Delete(_temp, true);

    private string Make(string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "img"); return path; }

    [Fact]
    public void A_picture_from_outside_is_copied_into_attachments_and_linked_relative_to_the_note()
    {
        var source = Make(Path.Combine(_temp, "Downloads", "My pic.png"));
        var (src, file, copied) = ImageImport.Import(Vault, "Attachments", Path.Combine(Vault, "Ideas", "Note.md"), source);
        Assert.True(copied);
        Assert.Equal(Path.Combine(Vault, "Attachments", "My pic.png"), file);
        Assert.True(File.Exists(file));
        Assert.Equal("../Attachments/My%20pic.png", src);
    }

    [Fact]
    public void A_picture_already_in_the_vault_is_linked_where_it_is()
    {
        var source = Make(Path.Combine(Vault, "Ideas", "sketch.jpg"));
        var (src, file, copied) = ImageImport.Import(Vault, "Attachments", Path.Combine(Vault, "Ideas", "Note.md"), source);
        Assert.False(copied);
        Assert.Equal(source, file);
        Assert.Equal("sketch.jpg", src);
    }

    [Fact]
    public void Name_clashes_get_a_number_instead_of_overwriting()
    {
        Make(Path.Combine(Vault, "Attachments", "a.png"));
        Make(Path.Combine(Vault, "Attachments", "a 2.png"));
        var source = Make(Path.Combine(_temp, "Downloads", "a.png"));
        var (src, _, _) = ImageImport.Import(Vault, "Attachments", Path.Combine(Vault, "Note.md"), source);
        Assert.Equal("Attachments/a%203.png", src);
    }

    [Fact]
    public void Brackets_are_escaped_so_markdown_does_not_cut_the_link_short()
    {
        Assert.Equal("Attachments/shot%20%281%29.png", ImageImport.RelativeSrc(Vault, Path.Combine(Vault, "Attachments", "shot (1).png")));
    }

    [Fact]
    public void A_sibling_folder_with_the_same_prefix_is_not_inside_the_vault()
    {
        Assert.False(ImageImport.IsInside(Path.Combine(_temp, "Vault2", "x.png"), Vault));
        Assert.True(ImageImport.IsInside(Path.Combine(Vault, "x.png"), Vault));
    }
}
