using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SoundGuard.Models;

namespace SoundGuard.Controls;

/// <summary>
/// Lightweight custom-drawn chart. No third-party chart library.
/// Draws an audio-style waveform (mirrored about the centre line), grid, dashed
/// threshold, x labels and a hover dot + tooltip.
/// Internally the data is dBFS; the chart shows 0..100 dB (dBFS + 100),
/// and the waveform amplitude radiates out from the centre = silence.
/// </summary>
public sealed class VolumeChart : FrameworkElement
{
    private const double DisplayOffset = 100.0;
    private const double MinDisplay = 0.0;
    private const double MaxDisplay = 100.0;
    private const double LeftMargin = 38.0;
    private const double TopMargin = 8.0;
    private const double RightMargin = 6.0;
    private const double BottomMargin = 24.0;

    // Palette fields for the custom-drawn chart; SetLightTheme swaps them live.
    private Brush _muteBrush = Freeze("#A7A7AE");
    private Brush _textBrush = Freeze("#F7F7F5");
    private Brush _accentBrush = Freeze("#F28A3C");
    private Brush _waveFillBrush = Freeze("#59F28A3C");
    private Brush _tooltipBrush = Freeze("#17171B");
    private Pen _gridPen = FreezePen(new Pen(Freeze("#1FFFFFFF"), 1));
    private Pen _wavePen = MakePen(Freeze("#F28A3C"), 1.4);
    private Pen _centerPen = FreezePen(new Pen(Freeze("#33FFFFFF"), 1));
    private Pen _thresholdPen = MakeDashedPen(Freeze("#EFEFF1"), 1, 7, 6);
    private Pen _dotPen = MakePen(Freeze("#F7F7F5"), 2);
    private Pen _tooltipBorderPen = FreezePen(new Pen(Freeze("#40FFFFFF"), 1));
    private readonly Typeface _textTypeface = new("Segoe UI");

    private IReadOnlyList<ChartPoint?> _points = Array.Empty<ChartPoint?>();
    private double _thresholdDbfs = -18;
    private int _rangeSeconds = 3600;
    private int _hoverIndex = -1;
    private bool _hasData;

    public VolumeChart()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    /// <summary>Switch the chart between the pitch-black dark palette and the light palette.</summary>
    public void SetLightTheme(bool light)
    {
        if (light)
        {
            _muteBrush = Freeze("#6E6961");
            _textBrush = Freeze("#1C1A17");
            _accentBrush = Freeze("#C2570F");
            _waveFillBrush = Freeze("#59C2570F");
            _tooltipBrush = Freeze("#FFFFFF");
            _gridPen = FreezePen(new Pen(Freeze("#26201A16"), 1));
            _wavePen = MakePen(Freeze("#C2570F"), 1.4);
            _centerPen = FreezePen(new Pen(Freeze("#33201A16"), 1));
            _thresholdPen = MakeDashedPen(Freeze("#574E45"), 1, 7, 6);
            _dotPen = MakePen(Freeze("#FFFFFF"), 2);
            _tooltipBorderPen = FreezePen(new Pen(Freeze("#33201A16"), 1));
        }
        else
        {
            _muteBrush = Freeze("#A7A7AE");
            _textBrush = Freeze("#F7F7F5");
            _accentBrush = Freeze("#F28A3C");
            _waveFillBrush = Freeze("#59F28A3C");
            _tooltipBrush = Freeze("#17171B");
            _gridPen = FreezePen(new Pen(Freeze("#1FFFFFFF"), 1));
            _wavePen = MakePen(Freeze("#F28A3C"), 1.4);
            _centerPen = FreezePen(new Pen(Freeze("#33FFFFFF"), 1));
            _thresholdPen = MakeDashedPen(Freeze("#EFEFF1"), 1, 7, 6);
            _dotPen = MakePen(Freeze("#F7F7F5"), 2);
            _tooltipBorderPen = FreezePen(new Pen(Freeze("#40FFFFFF"), 1));
        }
        InvalidateVisual();
    }

    public void SetData(IReadOnlyList<ChartPoint?> points, double thresholdDbfs, int rangeSeconds)
    {
        _points = points;
        _thresholdDbfs = thresholdDbfs;
        _rangeSeconds = rangeSeconds is 60 or 300 or 600 or 3600 or 21600 or 86400 ? rangeSeconds : 3600;
        _hoverIndex = -1;
        bool any = false;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] != null)
            {
                any = true;
                break;
            }
        }
        _hasData = any;
        InvalidateVisual();
    }

    // Let the whole area receive mouse events (FrameworkElement has no Background).
    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int best = FindNearestPoint(e.GetPosition(this));
        if (best != _hoverIndex)
        {
            _hoverIndex = best;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex != -1)
        {
            _hoverIndex = -1;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 40 || height < 40) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double plotWidth = Math.Max(1, width - LeftMargin - RightMargin);
        double plotHeight = Math.Max(1, height - TopMargin - BottomMargin);

        // Waveform is mirrored around this line: centre = silence, edges = loudest.
        double centerY = TopMargin + plotHeight / 2.0;
        double halfHeight = plotHeight / 2.0;

        double MapY(double db)
        {
            double value = Math.Clamp(db + DisplayOffset, MinDisplay, MaxDisplay);
            return centerY - value / (MaxDisplay - MinDisplay) * halfHeight;
        }

        // Uniform loudness grid, bottom to top: 0, 25, 50, 75, 100.
        for (int i = 0; i <= 4; i++)
        {
            double value = i * 25.0;
            double y = TopMargin + plotHeight * (1.0 - value / MaxDisplay);
            dc.DrawLine(_gridPen, new Point(LeftMargin, y), new Point(LeftMargin + plotWidth, y));

            var label = new FormattedText(
                value.ToString("0", CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _textTypeface,
                11.5,
                _muteBrush,
                dpi);
            dc.DrawText(label, new Point(LeftMargin - 8 - label.Width, y - label.Height / 2));
        }
        dc.DrawLine(_centerPen, new Point(LeftMargin, centerY), new Point(LeftMargin + plotWidth, centerY));

        if (_points.Count == 0) return;
        (DateTime start, double totalSeconds) = GetRange();

        double MapX(DateTime t) =>
            LeftMargin + Math.Clamp((t - start).TotalSeconds / totalSeconds, 0.0, 1.0) * plotWidth;

        double AmplitudePixels(double db)
        {
            double value = Math.Clamp(db + DisplayOffset, MinDisplay, MaxDisplay);
            return value / (MaxDisplay - MinDisplay) * halfHeight;
        }

        // Audio waveform: a filled envelope mirrored above and below the centre line.
        if (_hasData)
        {
            int count = _points.Count;
            int i = 0;
            while (i < count)
            {
                if (_points[i] == null)
                {
                    i++;
                    continue;
                }

                int segStart = i;
                int segEnd = i;
                while (segEnd + 1 < count && _points[segEnd + 1] != null) segEnd++;

                if (segStart == segEnd)
                {
                    ChartPoint p = _points[segStart]!.Value;
                    double x = MapX(p.Time);
                    double amp = AmplitudePixels(p.Dbfs!.Value);
                    dc.DrawLine(_wavePen, new Point(x, centerY - amp), new Point(x, centerY + amp));
                    i = segEnd + 1;
                    continue;
                }

                var fillGeometry = new StreamGeometry();
                var lineGeometry = new StreamGeometry();
                ChartPoint first = _points[segStart]!.Value;
                double firstX = MapX(first.Time);

                using (StreamGeometryContext fillCtx = fillGeometry.Open())
                {
                    fillCtx.BeginFigure(new Point(firstX, centerY - AmplitudePixels(first.Dbfs!.Value)), isFilled: true, isClosed: true);
                    for (int k = segStart + 1; k <= segEnd; k++)
                    {
                        ChartPoint p = _points[k]!.Value;
                        fillCtx.LineTo(new Point(MapX(p.Time), centerY - AmplitudePixels(p.Dbfs!.Value)), isStroked: false, isSmoothJoin: false);
                    }
                    for (int k = segEnd; k >= segStart; k--)
                    {
                        ChartPoint p = _points[k]!.Value;
                        fillCtx.LineTo(new Point(MapX(p.Time), centerY + AmplitudePixels(p.Dbfs!.Value)), isStroked: false, isSmoothJoin: false);
                    }
                }

                using (StreamGeometryContext lineCtx = lineGeometry.Open())
                {
                    lineCtx.BeginFigure(new Point(firstX, centerY - AmplitudePixels(first.Dbfs!.Value)), isFilled: false, isClosed: false);
                    for (int k = segStart + 1; k <= segEnd; k++)
                    {
                        ChartPoint p = _points[k]!.Value;
                        lineCtx.LineTo(new Point(MapX(p.Time), centerY - AmplitudePixels(p.Dbfs!.Value)), isStroked: true, isSmoothJoin: true);
                    }
                    lineCtx.BeginFigure(new Point(firstX, centerY + AmplitudePixels(first.Dbfs!.Value)), isFilled: false, isClosed: false);
                    for (int k = segStart + 1; k <= segEnd; k++)
                    {
                        ChartPoint p = _points[k]!.Value;
                        lineCtx.LineTo(new Point(MapX(p.Time), centerY + AmplitudePixels(p.Dbfs!.Value)), isStroked: true, isSmoothJoin: true);
                    }
                }

                fillGeometry.Freeze();
                lineGeometry.Freeze();
                dc.DrawGeometry(_waveFillBrush, null, fillGeometry);
                dc.DrawGeometry(null, _wavePen, lineGeometry);

                i = segEnd + 1;
            }
        }

        // Threshold line (dashed), mirrored as a limit boundary for the waveform.
        double thresholdY = MapY(_thresholdDbfs);
        double thresholdOffset = centerY - thresholdY;
        dc.DrawLine(_thresholdPen, new Point(LeftMargin, thresholdY), new Point(LeftMargin + plotWidth, thresholdY));
        dc.DrawLine(_thresholdPen, new Point(LeftMargin, centerY + thresholdOffset), new Point(LeftMargin + plotWidth, centerY + thresholdOffset));

        // X labels (5 across the range). Short ranges show seconds too.
        string timeFormat = _rangeSeconds < 3600 ? "HH:mm:ss" : "HH:mm";
        for (int i = 0; i <= 4; i++)
        {
            DateTime t = start.AddSeconds(totalSeconds * i / 4.0);
            var label = new FormattedText(
                t.ToString(timeFormat, CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _textTypeface,
                11.5,
                _muteBrush,
                dpi);
            double x = LeftMargin + plotWidth * i / 4.0;
            double textX = i == 0 ? x : (i == 4 ? x - label.Width : x - label.Width / 2);
            dc.DrawText(label, new Point(textX, TopMargin + plotHeight + 6));
        }

        // Hover dot + tooltip.
        if (_hoverIndex >= 0 && _hoverIndex < _points.Count && _points[_hoverIndex] != null)
        {
            ChartPoint p = _points[_hoverIndex]!.Value;
            double px = MapX(p.Time);
            double py = MapY(p.Dbfs!.Value);
            dc.DrawEllipse(_accentBrush, _dotPen, new Point(px, py), 5.5, 5.5);

            double shown = Math.Clamp(p.Dbfs!.Value + DisplayOffset, MinDisplay, MaxDisplay);
            string text = $"{p.Time:HH:mm} · {shown.ToString("0.0", CultureInfo.InvariantCulture)} dB";
            var tip = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _textTypeface, 12, _textBrush, dpi);
            double boxWidth = tip.Width + 18;
            double boxHeight = tip.Height + 8;
            double boxX = Math.Clamp(px - boxWidth / 2, LeftMargin, Math.Max(LeftMargin, LeftMargin + plotWidth - boxWidth));
            double boxY = Math.Max(2, py - boxHeight - 12);
            var box = new Rect(boxX, boxY, boxWidth, boxHeight);
            dc.DrawRoundedRectangle(_tooltipBrush, _tooltipBorderPen, box, 8, 8);
            dc.DrawText(tip, new Point(boxX + 9, boxY + 4));
        }
    }

    /// <summary>
    /// Time origin of the chart: the bucket time of the first sample in the list, or "now - range" when empty.
    /// The list always covers exactly the selected range, so index * step maps back to the first bucket.
    /// </summary>
    private (DateTime Start, double TotalSeconds) GetRange()
    {
        double total = _rangeSeconds;
        if (_points.Count > 0)
        {
            double bucketSeconds = total / _points.Count;
            for (int i = 0; i < _points.Count; i++)
            {
                if (_points[i] is { } p) return (p.Time.AddSeconds(-i * bucketSeconds), total);
            }
        }
        return (DateTime.Now.AddSeconds(-total), total);
    }

    private int FindNearestPoint(Point position)
    {
        if (_points.Count == 0 || !_hasData) return -1;
        double width = ActualWidth, height = ActualHeight;
        double plotWidth = Math.Max(1, width - LeftMargin - RightMargin);
        if (position.X < LeftMargin - 6 || position.X > LeftMargin + plotWidth + 6) return -1;
        if (position.Y < TopMargin - 6 || position.Y > height - BottomMargin + 6) return -1;

        (DateTime start, double totalSeconds) = GetRange();

        int best = -1;
        double bestDistance = 26.0;
        for (int i = 0; i < _points.Count; i++)
        {
            ChartPoint? p = _points[i];
            if (p == null) continue;
            double x = LeftMargin + Math.Clamp((p.Value.Time - start).TotalSeconds / totalSeconds, 0.0, 1.0) * plotWidth;
            double distance = Math.Abs(x - position.X);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Pen MakeDashedPen(Brush brush, double thickness, double dash, double gap)
    {
        var pen = new Pen(brush, thickness)
        {
            DashStyle = new DashStyle(new double[] { dash, gap }, 0),
            DashCap = PenLineCap.Flat,
        };
        pen.Freeze();
        return pen;
    }

    private static Pen FreezePen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }
}
