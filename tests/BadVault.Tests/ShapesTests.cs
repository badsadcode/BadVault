using BadVault.Services.Sketch;
using Xunit;

namespace BadVault.Tests;

public class ShapesTests
{
    private static readonly Random Hand = new(7);
    /// <summary>Drawn by hand: many points, each a little off.</summary>
    private static List<Pt> Wobbly(IReadOnlyList<Pt> corners, double wobble)
    {
        var drawn = new List<Pt>();
        for (int i = 1; i < corners.Count; i++)
            for (int k = 0; k < 40; k++)
                drawn.Add(new(corners[i - 1].X + (corners[i].X - corners[i - 1].X) * k / 40 + (Hand.NextDouble() - 0.5) * wobble,
                              corners[i - 1].Y + (corners[i].Y - corners[i - 1].Y) * k / 40 + (Hand.NextDouble() - 0.5) * wobble));
        drawn.Add(corners[^1]);
        return drawn;
    }

    [Fact]
    public void An_arrow_is_one_line_that_ends_in_a_head()
    {
        var a = Shapes.Make(ShapeKind.Arrow, new(0, 0), new(200, 0), 4);
        Assert.Equal(new Pt(200, 0), a[1]);
        Assert.Equal(a[1], a[3]);
        Assert.True(a[2].X < 200 && a[4].X < 200 && Math.Abs(a[2].Y + a[4].Y) < 1e-9 && a[2].Y != 0);
        Assert.True(Shapes.Make(ShapeKind.Arrow, new(0, 0), new(10, 0), 9)[2].X >= 5); // a short one has a small head
        Assert.All(Shapes.Make(ShapeKind.Arrow, new(5, 5), new(5, 5), 4), p => Assert.Equal(new Pt(5, 5), p));
    }

    [Fact]
    public void Boxes_and_circles_are_closed_and_fill_their_corners()
    {
        foreach (var kind in new[] { ShapeKind.Box, ShapeKind.Circle })
        {
            var s = Shapes.Make(kind, new(100, 80), new(20, 20), 4); // drawn from the bottom right
            Assert.Equal(s[0], s[^1]);
            Assert.Equal((20, 100, 20, 80), (s.Min(p => p.X), s.Max(p => p.X), Math.Round(s.Min(p => p.Y)), Math.Round(s.Max(p => p.Y))));
        }
    }

    [Theory]
    [InlineData(ShapeKind.Line, 100, 12, 100, 0)]
    [InlineData(ShapeKind.Line, -8, -90, 0, -90)]
    [InlineData(ShapeKind.Arrow, 100, 80, 90, 90)]
    [InlineData(ShapeKind.Box, 100, -40, 100, -100)]
    [InlineData(ShapeKind.Circle, -30, 70, -70, 70)]
    public void Shift_makes_it_straight(ShapeKind kind, double x, double y, double ex, double ey)
    {
        var p = Shapes.Straight(kind, new(0, 0), new(x, y));
        Assert.Equal((ex, ey), (Math.Round(p.X, 6) + 0.0, Math.Round(p.Y, 6) + 0.0));
    }

    [Fact]
    public void Snaps_to_the_grid()
    {
        Assert.Equal(new Pt(40, 60), Shapes.Snap(new(31, 69), 20));
        Assert.Equal(new Pt(31, 69), Shapes.Snap(new(31, 69), 0));
    }

    [Fact]
    public void A_wobbly_line_becomes_straight_and_a_nearly_level_one_level()
    {
        var r = Shapes.Recognize(Wobbly([new(10, 10), new(300, 200)], 12))!.Value;
        Assert.Equal((ShapeKind.Line, new Pt(300, 200)), (r.Kind, r.To));
        var level = Shapes.Recognize(Wobbly([new(300, 100), new(10, 110)], 10))!.Value;
        Assert.Equal(level.From.Y, level.To.Y);
        var upright = Shapes.Recognize(Wobbly([new(100, 10), new(108, 300)], 8))!.Value;
        Assert.Equal(upright.From.X, upright.To.X);
    }

    [Fact]
    public void Wobbly_circles_and_boxes_are_told_apart()
    {
        var round = Shapes.Recognize(Wobbly(Shapes.Make(ShapeKind.Circle, new(50, 50), new(250, 236), 4), 8))!.Value;
        Assert.Equal(ShapeKind.Circle, round.Kind);
        Assert.Equal(round.To.X - round.From.X, round.To.Y - round.From.Y, 6); // nearly round: round
        var oval = Shapes.Recognize(Wobbly(Shapes.Make(ShapeKind.Circle, new(50, 50), new(450, 200), 4), 8))!.Value;
        Assert.Equal(ShapeKind.Circle, oval.Kind);
        Assert.InRange(oval.To.X - oval.From.X, 385, 420);
        var box = Shapes.Recognize(Wobbly([new(50, 50), new(350, 58), new(345, 200), new(48, 195), new(60, 55)], 10))!.Value;
        Assert.Equal(ShapeKind.Box, box.Kind);
    }

    [Fact]
    public void Other_things_stay_as_they_are()
    {
        Assert.Null(Shapes.Recognize([new(1, 1)]));
        Assert.Null(Shapes.Recognize([new(1, 1), new(5, 5)]));                                               // a dot
        Assert.Null(Shapes.Recognize(Wobbly([new(0, 0), new(100, 150), new(200, 0)], 5)));                    // a V
        Assert.Null(Shapes.Recognize(Wobbly([new(0, 0), new(40, 100), new(80, 0), new(120, 100), new(160, 0)], 5))); // a zigzag
        Assert.Null(Shapes.Recognize(Wobbly([new(0, 0), new(200, 10), new(0, 20), new(200, 25), new(5, 10)], 4)));   // a scribble
    }
}
