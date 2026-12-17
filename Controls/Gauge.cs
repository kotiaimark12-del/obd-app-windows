using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ObdScanner.Controls;

/// <summary>Round 270° arc gauge: big value in the middle, title at the bottom gap.</summary>
public class Gauge : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<Gauge, double>(nameof(Value));
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<Gauge, double>(nameof(Minimum));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<Gauge, double>(nameof(Maximum), 100);
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<Gauge, string>(nameof(Title), "");
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<Gauge, string>(nameof(Unit), "");
    public static readonly StyledProperty<IBrush> AccentProperty = AvaloniaProperty.Register<Gauge, IBrush>(nameof(Accent), Brushes.DeepSkyBlue);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public IBrush Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    static Gauge() =>
        AffectsRender<Gauge>(ValueProperty, MinimumProperty, MaximumProperty, TitleProperty, UnitProperty, AccentProperty);

    private IBrush Res(string key, string fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : new SolidColorBrush(Color.Parse(fallback));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property.Name == nameof(ActualThemeVariant)) InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 20) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double thick = size * 0.085, r = size / 2 - thick;

        var track = new Pen(Res("GaugeTrack", "#222C38"), thick, lineCap: PenLineCap.Round);
        ctx.DrawGeometry(null, track, Arc(c, r, 135, 270));

        double span = Maximum - Minimum;
        double t = span <= 0 ? 0 : Math.Clamp((Value - Minimum) / span, 0, 1);
        if (t > 0.002)
            ctx.DrawGeometry(null, new Pen(Accent, thick, lineCap: PenLineCap.Round), Arc(c, r, 135, 270 * t));

        Text(ctx, Value.ToString(Maximum >= 500 ? "0" : "0.#", CultureInfo.InvariantCulture),
             size * 0.22, FontWeight.Bold, Res("TextMain", "#FFFFFF"), c.X, c.Y - size * 0.05);
        Text(ctx, Unit, size * 0.08, FontWeight.Normal, Res("TextMuted", "#7D8A9A"), c.X, c.Y + size * 0.13);
        Text(ctx, Title.ToUpperInvariant(), size * 0.075, FontWeight.SemiBold, Res("TextMuted", "#A9B4C2"),
             c.X, c.Y + r * 0.88);
    }

    private static void Text(DrawingContext ctx, string s, double px, FontWeight w, IBrush b, double cx, double cy)
    {
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, w), px, b);
        ctx.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
    }

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        Point P(double deg) { var a = deg * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
        var g = new StreamGeometry();
        using var gc = g.Open();
        gc.BeginFigure(P(startDeg), false);
        gc.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise);
        gc.EndFigure(false);
        return g;
    }
}
