using System.Text.RegularExpressions;
using Xunit;

namespace BadVault.Tests;

/// <summary>The icon names, the SVGs and the code belong together; tools/build_icons.py keeps them so.</summary>
public class IconTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BadVault.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("BadVault.sln not found above the tests");
    }

    [Fact]
    public void EverySvgHasANameAndEveryNameAnSvg()
    {
        static string Pascal(string name) => string.Concat(name.Split('-').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        var svgs = Directory.GetFiles(Path.Combine(Root(), "assets", "icons"), "*.svg")
            .Select(f => Pascal(Path.GetFileNameWithoutExtension(f))).Order(StringComparer.Ordinal);
        var names = Regex.Matches(File.ReadAllText(Path.Combine(Root(), "src", "BadVault", "Icons.cs")), @"const string (\w+)")
            .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal);
        Assert.Equal(svgs, names); // different? run: python tools/build_icons.py
    }

    [Fact]
    public void SymbolsInTheCodeHaveNames()
    {
        // Only the window buttons (minimise, maximise, restore, close) still use Windows' own symbols.
        var windowButtons = new[] { "E921", "E922", "E923", "E8BB" };
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Root(), "src", "BadVault"), "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Root(), file).Replace('\\', '/');
            if (Path.GetExtension(file) is not (".cs" or ".xaml") || relative.Contains("/obj/") || relative.Contains("/bin/") || relative.EndsWith("/Icons.cs")) continue;
            string text = File.ReadAllText(file);
            found.AddRange(Regex.Matches(text, @"(?:&#x|\\u)([EeFf][0-9A-Fa-f]{3})").Select(m => m.Groups[1].Value.ToUpperInvariant())
                .Concat(Regex.Matches(text, "[-]").Select(m => ((int)m.Value[0]).ToString("X4")))
                .Where(code => string.CompareOrdinal(code, "F8FF") <= 0)
                .Where(code => !(relative.Contains("/Views/MainWindow.xaml") && windowButtons.Contains(code)))
                .Select(code => $"{relative}: {code}"));
        }
        Assert.Empty(found); // use a name from Icons instead
    }
}
