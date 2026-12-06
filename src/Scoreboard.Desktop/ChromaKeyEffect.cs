using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Makes one selected colour transparent in a video picture. The colour and its tolerance are
/// passed to a small pixel shader, so a green screen works on live camera frames, decoded replay
/// frames and file video alike; nothing is left behind as a black or green rectangle.
/// </summary>
public sealed class ChromaKeyEffect : ShaderEffect
{
    static readonly PixelShader Shader = new()
    {
        UriSource = new Uri("pack://application:,,,/ScorePlus;component/Assets/ChromaKey.ps", UriKind.Absolute)
    };

    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty(
        nameof(Input), typeof(ChromaKeyEffect), 0);

    public static readonly DependencyProperty KeyColorProperty = DependencyProperty.Register(
        nameof(KeyColor), typeof(Color), typeof(ChromaKeyEffect),
        new UIPropertyMetadata(Color.FromRgb(0, 177, 64), PixelShaderConstantCallback(0)));

    /// <summary>RGB distance still treated as the key colour. 0 keys only the exact colour.</summary>
    public static readonly DependencyProperty ToleranceProperty = DependencyProperty.Register(
        nameof(Tolerance), typeof(double), typeof(ChromaKeyEffect),
        new UIPropertyMetadata(0.16, PixelShaderConstantCallback(1)));

    public ChromaKeyEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(KeyColorProperty);
        UpdateShaderValue(ToleranceProperty);
    }

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Color KeyColor
    {
        get => (Color)GetValue(KeyColorProperty);
        set => SetValue(KeyColorProperty, value);
    }

    public double Tolerance
    {
        get => (double)GetValue(ToleranceProperty);
        set => SetValue(ToleranceProperty, Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1));
    }
}

/// <summary>
/// Puts a picture through one shader pass per key. WPF applies a single Effect to an element, so a
/// clip with two backdrops is wrapped in a Border per colour: each Border keys its whole subtree,
/// and the picture comes out with every colour removed in a single rendered frame.
/// </summary>
public static class ChromaKeyStack
{
    /// <summary>The keys that will actually run: a usable colour and a non-zero reach. A zero
    /// tolerance is the operator switching that row off.</summary>
    public static List<(Color Colour, double Tolerance)> Active(IEnumerable<ChromaKeySpec>? keys)
    {
        var list = new List<(Color, double)>();
        foreach (var key in keys ?? [])
        {
            if (key is null || key.Tolerance <= 0) continue;
            if (!TryParse(key.Color, out var colour)) continue;
            list.Add((colour, Math.Clamp(key.Tolerance, 0, 1)));
            if (list.Count >= ChromaKeySpec.Max) break;
        }
        return list;
    }

    /// <summary>Wraps the picture in one Border per key. With no keys the picture comes back
    /// untouched, so the caller can add either result to its panel.</summary>
    public static FrameworkElement Wrap(FrameworkElement inner, IEnumerable<ChromaKeySpec>? keys)
    {
        var active = Active(keys);
        FrameworkElement current = inner;
        // The last key is the innermost pass: a Border's effect applies to its whole child tree.
        for (var index = active.Count - 1; index >= 0; index--)
        {
            var (colour, tolerance) = active[index];
            current = new Border
            {
                Child = current,
                Effect = new ChromaKeyEffect { KeyColor = colour, Tolerance = tolerance }
            };
        }
        return current;
    }

    public static bool TryParse(string? text, out Color colour)
    {
        colour = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            if (ColorConverter.ConvertFromString(text.Trim()) is Color parsed)
            {
                colour = parsed;
                return true;
            }
        }
        catch { }
        return false;
    }
}