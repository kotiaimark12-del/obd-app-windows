using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ObdScanner.Controls;

/// <summary>Simple auto-scaling line chart for the live graph page.</summary>
public class LineChart : Control
{
    public double[] Data { get; set; } = Array.Empty<double>();

    private IBrush Res(string key, string fb) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : new SolidColorBrush(Color.Parse(fb));

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 80 || h < 60) return;
        double left = 46, top = 8, pw = w - left - 8, ph = h - top - 8;
        var grid = new Pen(Res("GaugeTrack", "#222C38"), 1);
        for (int i = 0; i <= 4; i++)
            ctx.DrawLine(grid, new Point(left, top + ph * i / 4), new Point(left + pw, top + ph * i / 4));
        if (Data.Length < 2) return;

        double min = Data.Min(), max = Data.Max();
        if (max - min < 1e-6) { min -= 1; max += 1; }
        double pad = (max - min) * 0.08; min -= pad; max += pad;

        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            for (int i = 0; i < Data.Length; i++)
            {
                var p = new Point(left + pw * i / (Data.Length - 1), top + ph * (1 - (Data[i] - min) / (max - min)));
                if (i == 0) gc.BeginFigure(p, false); else gc.LineTo(p);
            }
            gc.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Res("Accent", "#1E7BFF"), 2.5, lineJoin: PenLineJoin.Round), g);
        Label(ctx, max.ToString("0.#", CultureInfo.InvariantCulture), top);
        Label(ctx, min.ToString("0.#", CultureInfo.InvariantCulture), top + ph - 14);
    }

    private void Label(DrawingContext ctx, string s, double y)
    {
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 11, Res("TextMuted", "#8E9BAB"));
        ctx.DrawText(ft, new Point(2, y));
    }
}
