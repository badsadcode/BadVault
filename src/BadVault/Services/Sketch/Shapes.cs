namespace BadVault.Services.Sketch;

public readonly record struct Pt(double X, double Y)
{
    public double To(Pt other) => Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));
}

public enum ShapeKind { Line, Arrow, Box, Circle }

/// <summary>
/// The Sketchpad's shapes, as the points of one pen line each: so the lasso, the eraser, undo and saving treat them like
/// anything else that's drawn. Also turns a wobbly line, box or circle into a proper one. No WPF in here, so it can be tested anywhere.
/// </summary>
public static class Shapes
{
    /// <param name="penWidth">Decides the size of an arrow's head.</param>
    public static Pt[] Make(ShapeKind kind, Pt from, Pt to, double penWidth) => kind switch
    {
        ShapeKind.Line => [from, to],
        ShapeKind.Arrow => Arrow(from, to, penWidth),
        ShapeKind.Box => [from, new(to.X, from.Y), to, new(from.X, to.Y), from],
        _ => Ellipse(from, to),
    };

    private static Pt[] Arrow(Pt from, Pt to, double penWidth)
    {
        double length = from.To(to);
        if (length == 0) return [from, to];
        double head = Math.Min(10 + penWidth * 3, length * 0.5), angle = Math.Atan2(from.Y - to.Y, from.X - to.X);
        Pt Barb(double turn) => new(to.X + head * Math.Cos(angle + turn), to.Y + head * Math.Sin(angle + turn));
        return [from, to, Barb(0.5), to, Barb(-0.5)]; // one line: there, and both sides of the head
    }

    private static Pt[] Ellipse(Pt a, Pt b)
    {
        double cx = (a.X + b.X) / 2, cy = (a.Y + b.Y) / 2, rx = Math.Abs(a.X - b.X) / 2, ry = Math.Abs(a.Y - b.Y) / 2;
        int n = (int)Math.Clamp(Math.Max(rx, ry) / 2, 32, 180); // enough corners to look round
        var points = new Pt[n + 1];
        for (int i = 0; i <= n; i++) points[i] = new(cx + rx * Math.Cos(2 * Math.PI * (i % n) / n), cy + ry * Math.Sin(2 * Math.PI * (i % n) / n));
        return points;
    }

    /// <summary>Shift: lines go straight across, up or at 45 degrees; boxes become squares, ellipses circles.</summary>
    public static Pt Straight(ShapeKind kind, Pt from, Pt to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        if (kind is ShapeKind.Box or ShapeKind.Circle)
        {
            double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
            return new(from.X + (dx < 0 ? -side : side), from.Y + (dy < 0 ? -side : side));
        }
        double step = Math.PI / 4, angle = Math.Round(Math.Atan2(dy, dx) / step) * step;
        double length = dx * Math.Cos(angle) + dy * Math.Sin(angle); // as far as the mouse got in that direction
        return new(from.X + length * Math.Cos(angle), from.Y + length * Math.Sin(angle));
    }

    public static Pt Snap(Pt p, double grid) => grid <= 0 ? p : new(Math.Round(p.X / grid) * grid, Math.Round(p.Y / grid) * grid);

    // ------------------------------------------------------------------ straightening

    /// <summary>
    /// What a wobbly line was meant to be: a straight line, a box or a circle. Null when it's none of them, and it should stay
    /// as it is.
    /// </summary>
    public static (ShapeKind Kind, Pt From, Pt To)? Recognize(IReadOnlyList<Pt> drawn)
    {
        if (drawn.Count < 2) return null;
        double left = drawn.Min(p => p.X), right = drawn.Max(p => p.X), top = drawn.Min(p => p.Y), bottom = drawn.Max(p => p.Y);
        double size = Math.Sqrt((right - left) * (right - left) + (bottom - top) * (bottom - top));
        if (size < 12) return null;
        Pt first = drawn[0], last = drawn[^1];

        double chord = first.To(last);
        if (chord > size * 0.8)
        {
            double off = drawn.Max(p => Math.Abs((last.X - first.X) * (first.Y - p.Y) - (first.X - p.X) * (last.Y - first.Y)) / chord);
            if (off > chord * 0.15) return null; // a curve, on purpose
            // Nearly level or upright was meant to be exactly that.
            double angle = Math.Atan2(last.Y - first.Y, last.X - first.X) * 180 / Math.PI;
            if (Math.Abs(angle) < 5 || Math.Abs(angle) > 175) last = last with { Y = first.Y };
            else if (Math.Abs(Math.Abs(angle) - 90) < 5) last = last with { X = first.X };
            return (ShapeKind.Line, first, last);
        }
        // Closed, more or less, and not a flat scribble.
        double w = right - left, h = bottom - top;
        if (chord > size * 0.3 || Math.Min(w, h) < Math.Max(w, h) * 0.15) return null;

        // How far the drawn points are from each shape on average, measured in the shape's own size.
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        var even = Evenly(drawn, 120);
        double fromRound = even.Average(p => Math.Abs(Math.Sqrt(Sq((p.X - cx) / (w / 2)) + Sq((p.Y - cy) / (h / 2))) - 1));
        double fromBox = even.Average(p => 1 - Math.Max(Math.Abs(p.X - cx) / (w / 2), Math.Abs(p.Y - cy) / (h / 2)));
        if (Math.Min(fromRound, fromBox) > 0.2) return null;
        if (Math.Min(w, h) > Math.Max(w, h) * 0.85) // nearly as wide as high was meant to be square or round
        {
            double half = (w + h) / 4;
            (left, right, top, bottom) = (cx - half, cx + half, cy - half, cy + half);
        }
        return (fromBox < fromRound ? ShapeKind.Box : ShapeKind.Circle, new(left, top), new(right, bottom));
    }

    private static double Sq(double x) => x * x;

    /// <summary>Points at even distances along the line: a slow hand leaves many in one place, and they'd count too much.</summary>
    private static List<Pt> Evenly(IReadOnlyList<Pt> line, int count)
    {
        double total = 0;
        for (int i = 1; i < line.Count; i++) total += line[i - 1].To(line[i]);
        double step = total / count, next = step;
        var even = new List<Pt>(count + 1) { line[0] };
        double done = 0;
        for (int i = 1; i < line.Count; i++)
        {
            double piece = line[i - 1].To(line[i]);
            while (piece > 0 && next <= done + piece && even.Count <= count)
            {
                double t = (next - done) / piece;
                even.Add(new(line[i - 1].X + (line[i].X - line[i - 1].X) * t, line[i - 1].Y + (line[i].Y - line[i - 1].Y) * t));
                next += step;
            }
            done += piece;
        }
        return even;
    }
}
