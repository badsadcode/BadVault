using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace BadVault.Controls;

/// <summary>
/// Shows the Sketchpad's white paper dark on a dark theme: black lines look white, colours keep their hue. Only the screen
/// changes; the strokes and the saved picture stay made for paper. The sums are in Assets/DarkPaper.hlsl.
/// </summary>
public sealed class DarkPaper : ShaderEffect
{
    private static readonly PixelShader Shader = new() { UriSource = new Uri("pack://application:,,,/BadVault;component/Assets/DarkPaper.ps") };

    public static readonly DependencyProperty SheetProperty = RegisterPixelShaderSamplerProperty(nameof(Sheet), typeof(DarkPaper), 0);
    public static readonly DependencyProperty PaperProperty = DependencyProperty.Register(nameof(Paper), typeof(Color), typeof(DarkPaper),
        new UIPropertyMetadata(Colors.Black, PixelShaderConstantCallback(0)));

    public Brush Sheet { get => (Brush)GetValue(SheetProperty); set => SetValue(SheetProperty, value); }
    /// <summary>What white becomes.</summary>
    public Color Paper { get => (Color)GetValue(PaperProperty); set => SetValue(PaperProperty, value); }

    public DarkPaper(Color paper)
    {
        PixelShader = Shader;
        Paper = paper;
        UpdateShaderValue(SheetProperty);
        UpdateShaderValue(PaperProperty);
    }

    /// <summary>How a colour looks on that paper.</summary>
    public static Color Look(Color c, Color paper)
    {
        double r = 1 - c.R / 255.0, g = 1 - c.G / 255.0, b = 1 - c.B / 255.0;
        return Color.FromArgb(c.A,
            Mix(paper.R, -0.574 * r + 1.430 * g + 0.144 * b),
            Mix(paper.G, 0.426 * r + 0.430 * g + 0.144 * b),
            Mix(paper.B, 0.426 * r + 1.430 * g - 0.856 * b));

        static byte Mix(byte paper, double t) => (byte)Math.Round(paper + (255 - paper) * Math.Clamp(t, 0, 1));
    }
}
