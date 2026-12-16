using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Nunute.Controls;

public sealed class SparklineControl : FrameworkElement
{
    private readonly List<double> _primaryValues = new();
    private readonly List<double> _secondaryValues = new();
    private int _maxPoints = 45;

    public Color PrimaryColor { get; set; } = (Color)ColorConverter.ConvertFromString("#38BDF8");
    public Color SecondaryColor { get; set; } = (Color)ColorConverter.ConvertFromString("#10B981");
    public bool AutoScale { get; set; } = false;
    public double FixedMax { get; set; } = 100.0;
    public double MinAutoScale { get; set; } = 100.0; // ex: 100 Ko/s minimum pour le réseau

    public SparklineControl()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
    }

    public void AddSample(double primary, double? secondary = null)
    {
        _primaryValues.Add(Math.Max(0, primary));
        if (_primaryValues.Count > _maxPoints)
            _primaryValues.RemoveAt(0);

        if (secondary.HasValue)
        {
            _secondaryValues.Add(Math.Max(0, secondary.Value));
            if (_secondaryValues.Count > _maxPoints)
                _secondaryValues.RemoveAt(0);
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4)
            return;

        // Fond subtil du graphique
        var bgBrush = new SolidColorBrush(Color.FromArgb(28, 148, 163, 184));
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(35, 148, 163, 184)), 1.0);
        gridPen.Freeze();

        dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, w, h), 4, 4);

        // Ligne médiane (50 %)
        double midY = Math.Round(h * 0.5) + 0.5;
        dc.DrawLine(gridPen, new Point(0, midY), new Point(w, midY));

        if (_primaryValues.Count < 2)
            return;

        double maxVal = FixedMax;
        if (AutoScale)
        {
            double peak1 = _primaryValues.Max();
            double peak2 = _secondaryValues.Count > 0 ? _secondaryValues.Max() : 0;
            maxVal = Math.Max(MinAutoScale, Math.Max(peak1, peak2) * 1.15);
        }

        if (maxVal <= 0)
            maxVal = 1;

        if (_secondaryValues.Count >= 2)
            DrawSeries(dc, _secondaryValues, w, h, maxVal, SecondaryColor, fillOpacity: 40);

        DrawSeries(dc, _primaryValues, w, h, maxVal, PrimaryColor, fillOpacity: 65);
    }

    private void DrawSeries(DrawingContext dc, List<double> values, double w, double h, double maxVal, Color color, byte fillOpacity)
    {
        int count = values.Count;
        double stepX = w / (_maxPoints - 1);
        double startX = w - (count - 1) * stepX;

        var points = new Point[count];
        for (int i = 0; i < count; i++)
        {
            double ratio = Math.Clamp(values[i] / maxVal, 0.0, 1.0);
            double x = startX + i * stepX;
            double y = (h - 2) - ratio * (h - 4);
            points[i] = new Point(x, y);
        }

        // Zone remplie sous la courbe
        var fillGeometry = new StreamGeometry();
        using (StreamGeometryContext ctx = fillGeometry.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, h), isFilled: true, isClosed: true);
            for (int i = 0; i < count; i++)
                ctx.LineTo(points[i], isStroked: false, isSmoothJoin: true);
            ctx.LineTo(new Point(points[^1].X, h), isStroked: false, isSmoothJoin: false);
        }
        fillGeometry.Freeze();

        var fillBrush = new LinearGradientBrush(
            Color.FromArgb(fillOpacity, color.R, color.G, color.B),
            Color.FromArgb(6, color.R, color.G, color.B),
            new Point(0, 0),
            new Point(0, 1));
        fillBrush.Freeze();

        dc.DrawGeometry(fillBrush, null, fillGeometry);

        // Ligne principale
        var lineGeometry = new StreamGeometry();
        using (StreamGeometryContext ctx = lineGeometry.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 1; i < count; i++)
                ctx.LineTo(points[i], isStroked: true, isSmoothJoin: true);
        }
        lineGeometry.Freeze();

        var penBrush = new SolidColorBrush(color);
        penBrush.Freeze();
        var pen = new Pen(penBrush, 1.6);
        pen.Freeze();

        dc.DrawGeometry(null, pen, lineGeometry);
    }
}