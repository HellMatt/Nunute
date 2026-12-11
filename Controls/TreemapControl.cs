using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute.Controls;

public sealed class TreemapControl : FrameworkElement
{
    private sealed record TreemapBox(
        Rect Bounds,
        DiskNode Node,
        bool IsContainerHeader,
        int Depth);

    private readonly List<TreemapBox> _boxes = new();
    private TreemapBox? _hoveredBox;
    private ToolTip? _hoverToolTip;

    public static readonly DependencyProperty RootNodeProperty =
        DependencyProperty.Register(
            nameof(RootNode),
            typeof(DiskNode),
            typeof(TreemapControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnLayoutInputsChanged));

    public static readonly DependencyProperty HighlightedExtensionProperty =
        DependencyProperty.Register(
            nameof(HighlightedExtension),
            typeof(string),
            typeof(TreemapControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedNodeProperty =
        DependencyProperty.Register(
            nameof(SelectedNode),
            typeof(DiskNode),
            typeof(TreemapControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DiskNode? RootNode
    {
        get => (DiskNode?)GetValue(RootNodeProperty);
        set => SetValue(RootNodeProperty, value);
    }

    public string? HighlightedExtension
    {
        get => (string?)GetValue(HighlightedExtensionProperty);
        set => SetValue(HighlightedExtensionProperty, value);
    }

    public DiskNode? SelectedNode
    {
        get => (DiskNode?)GetValue(SelectedNodeProperty);
        set => SetValue(SelectedNodeProperty, value);
    }

    public event EventHandler<DiskNode>? NodeClicked;
    public event EventHandler<DiskNode>? NodeDoubleClicked;
    public event EventHandler<DiskNode>? NodeContextRequested;

    public TreemapControl()
    {
        ClipToBounds = true;
        _hoverToolTip = new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
        ToolTip = _hoverToolTip;
    }

    private static void OnLayoutInputsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TreemapControl ctrl)
            ctrl._hoveredBox = null;
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _boxes.Clear();

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4)
            return;

        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(0, 0, w, h));

        DiskNode? root = RootNode;
        if (root is null || root.Size <= 0 || root.Children.Count == 0)
            return;

        BuildTreemapRecursive(root, new Rect(1, 1, w - 2, h - 2), depth: 0);

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var headerTypeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(190, 15, 23, 42)), 1.0);
        borderPen.Freeze();

        var selectedPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 2.0);
        selectedPen.Freeze();

        var highlightPen = new Pen(new SolidColorBrush(Color.FromRgb(250, 204, 21)), 2.0);
        highlightPen.Freeze();

        string? extFilter = HighlightedExtension;
        bool hasExtFilter = extFilter is not null;

        foreach (TreemapBox box in _boxes)
        {
            Rect r = box.Bounds;
            if (r.Width < 1.5 || r.Height < 1.5)
                continue;

            bool matchesExt = hasExtFilter &&
                              !box.Node.IsDirectory &&
                              string.Equals(box.Node.Extension, extFilter, StringComparison.OrdinalIgnoreCase);

            if (box.IsContainerHeader)
            {
                var headerBg = new SolidColorBrush(Color.FromRgb(30, 41, 59));
                dc.DrawRectangle(headerBg, borderPen, r);

                if (r.Width > 34 && r.Height >= 13)
                {
                    string caption = $"{box.Node.Name}\\ ({box.Node.SizeFormatted})";
                    DrawClippedText(dc, caption, r, headerTypeface, 10.5, Brushes.White, dpi, paddingX: 4);
                }
                continue;
            }

            Color baseColor = box.Node.AccentColor;
            if (hasExtFilter && !matchesExt)
                baseColor = Color.FromArgb(75, baseColor.R, baseColor.G, baseColor.B);

            Brush fillBrush = CreateCushionBrush(baseColor);
            Pen activePen = matchesExt
                ? highlightPen
                : (ReferenceEquals(box.Node, SelectedNode) ? selectedPen : borderPen);

            dc.DrawRectangle(fillBrush, activePen, r);

            if (r.Width >= 42 && r.Height >= 18)
            {
                string label = r.Height >= 32
                    ? $"{box.Node.Name}\n{box.Node.SizeFormatted}"
                    : $"{box.Node.Name} ({box.Node.SizeFormatted})";

                DrawClippedText(dc, label, r, typeface, 10.5, Brushes.White, dpi, paddingX: 4);
            }
        }

        if (_hoveredBox is not null && _hoveredBox.Bounds.Width > 1 && _hoveredBox.Bounds.Height > 1)
        {
            var hoverPen = new Pen(Brushes.White, 1.8);
            hoverPen.Freeze();
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)), hoverPen, _hoveredBox.Bounds);
        }
    }

    private void BuildTreemapRecursive(DiskNode parent, Rect area, int depth)
    {
        if (area.Width < 4 || area.Height < 4 || depth > 3)
            return;

        List<DiskNode> validChildren = parent.Children
            .Where(c => c.Size > 0)
            .OrderByDescending(c => c.Size)
            .ToList();

        if (validChildren.Count == 0)
            return;

        double totalSize = validChildren.Sum(c => (double)c.Size);
        if (totalSize <= 0)
            return;

        var rects = Squarify(validChildren, area, totalSize);
        for (int i = 0; i < validChildren.Count; i++)
        {
            DiskNode child = validChildren[i];
            Rect childRect = rects[i];

            if (childRect.Width < 1.5 || childRect.Height < 1.5)
                continue;

            bool canExpandFolder = child.IsDirectory &&
                                   child.Children.Count > 0 &&
                                   depth < 2 &&
                                   childRect.Width >= 68 &&
                                   childRect.Height >= 46;

            if (canExpandFolder)
            {
                const double headerH = 17.0;
                var headerRect = new Rect(childRect.X, childRect.Y, childRect.Width, headerH);
                _boxes.Add(new TreemapBox(headerRect, child, IsContainerHeader: true, depth));

                var innerRect = new Rect(
                    childRect.X + 1.5,
                    childRect.Y + headerH,
                    Math.Max(0, childRect.Width - 3.0),
                    Math.Max(0, childRect.Height - headerH - 1.5));

                BuildTreemapRecursive(child, innerRect, depth + 1);
            }
            else
            {
                _boxes.Add(new TreemapBox(childRect, child, IsContainerHeader: false, depth));
            }
        }
    }

    private static List<Rect> Squarify(List<DiskNode> items, Rect bounds, double totalWeight)
    {
        var result = new List<Rect>(items.Count);
        double totalArea = bounds.Width * bounds.Height;
        if (totalArea <= 0 || totalWeight <= 0)
        {
            for (int i = 0; i < items.Count; i++)
                result.Add(Rect.Empty);
            return result;
        }

        double[] areas = items.Select(it => (it.Size / totalWeight) * totalArea).ToArray();
        Rect remaining = bounds;
        int index = 0;

        while (index < areas.Length)
        {
            if (remaining.Width <= 0.5 || remaining.Height <= 0.5)
            {
                while (index < areas.Length)
                {
                    result.Add(Rect.Empty);
                    index++;
                }
                break;
            }

            bool horizontalRow = remaining.Width >= remaining.Height;
            double side = horizontalRow ? remaining.Height : remaining.Width;

            var row = new List<double> { areas[index] };
            double rowSum = areas[index];
            double bestWorst = WorstAspectRatio(row, rowSum, side);
            index++;

            while (index < areas.Length)
            {
                double nextArea = areas[index];
                if (nextArea <= 0)
                {
                    row.Add(0);
                    index++;
                    continue;
                }

                row.Add(nextArea);
                double candidateSum = rowSum + nextArea;
                double candidateWorst = WorstAspectRatio(row, candidateSum, side);

                if (candidateWorst <= bestWorst)
                {
                    rowSum = candidateSum;
                    bestWorst = candidateWorst;
                    index++;
                }
                else
                {
                    row.RemoveAt(row.Count - 1);
                    break;
                }
            }

            double thickness = side > 0 ? (rowSum / side) : 0;
            double offset = 0;

            foreach (double cellArea in row)
            {
                double length = thickness > 0 ? (cellArea / thickness) : 0;
                Rect cellRect = horizontalRow
                    ? new Rect(remaining.X, remaining.Y + offset, Math.Min(thickness, remaining.Width), Math.Min(length, remaining.Height - offset))
                    : new Rect(remaining.X + offset, remaining.Y, Math.Min(length, remaining.Width - offset), Math.Min(thickness, remaining.Height));

                result.Add(cellRect);
                offset += length;
            }

            remaining = horizontalRow
                ? new Rect(remaining.X + thickness, remaining.Y, Math.Max(0, remaining.Width - thickness), remaining.Height)
                : new Rect(remaining.X, remaining.Y + thickness, remaining.Width, Math.Max(0, remaining.Height - thickness));
        }

        return result;
    }

    private static double WorstAspectRatio(List<double> row, double sum, double side)
    {
        if (sum <= 0 || side <= 0)
            return double.MaxValue;

        double maxVal = 0;
        double minVal = double.MaxValue;
        foreach (double a in row)
        {
            if (a <= 0)
                continue;
            if (a > maxVal) maxVal = a;
            if (a < minVal) minVal = a;
        }

        if (minVal == double.MaxValue || minVal <= 0)
            return double.MaxValue;

        double s2 = side * side;
        double sum2 = sum * sum;
        return Math.Max((s2 * maxVal) / sum2, sum2 / (s2 * minVal));
    }

    private static Brush CreateCushionBrush(Color c)
    {
        Color light = Color.FromArgb(
            c.A,
            (byte)Math.Min(255, c.R + 28),
            (byte)Math.Min(255, c.G + 28),
            (byte)Math.Min(255, c.B + 28));

        Color dark = Color.FromArgb(
            c.A,
            (byte)Math.Max(0, c.R - 42),
            (byte)Math.Max(0, c.G - 42),
            (byte)Math.Max(0, c.B - 42));

        var brush = new LinearGradientBrush(light, dark, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static void DrawClippedText(
        DrawingContext dc,
        string text,
        Rect bounds,
        Typeface typeface,
        double fontSize,
        Brush foreground,
        double dpi,
        double paddingX)
    {
        double maxTextWidth = bounds.Width - (paddingX * 2);
        double maxTextHeight = bounds.Height - 2;
        if (maxTextWidth <= 6 || maxTextHeight <= 6)
            return;

        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            foreground,
            dpi)
        {
            MaxTextWidth = maxTextWidth,
            MaxTextHeight = maxTextHeight,
            Trimming = TextTrimming.CharacterEllipsis
        };

        dc.PushClip(new RectangleGeometry(bounds));
        dc.DrawText(ft, new Point(bounds.X + paddingX, bounds.Y + 2));
        dc.Pop();
    }

    private TreemapBox? HitTestBox(Point pt)
    {
        for (int i = _boxes.Count - 1; i >= 0; i--)
        {
            if (_boxes[i].Bounds.Contains(pt))
                return _boxes[i];
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        TreemapBox? hit = HitTestBox(e.GetPosition(this));
        if (!ReferenceEquals(hit, _hoveredBox))
        {
            _hoveredBox = hit;
            if (_hoverToolTip is not null)
            {
                if (hit is not null)
                {
                    DiskNode n = hit.Node;
                    _hoverToolTip.Content = $"{n.FullPath}\n{n.SizeFormatted} ({n.PercentFormatted})";
                    _hoverToolTip.IsOpen = true;
                }
                else
                {
                    _hoverToolTip.IsOpen = false;
                }
            }
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverToolTip is not null)
            _hoverToolTip.IsOpen = false;

        if (_hoveredBox is not null)
        {
            _hoveredBox = null;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        TreemapBox? hit = HitTestBox(e.GetPosition(this));
        if (hit is null)
            return;

        SelectedNode = hit.Node;
        if (e.ClickCount == 2)
            NodeDoubleClicked?.Invoke(this, hit.Node);
        else
            NodeClicked?.Invoke(this, hit.Node);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        TreemapBox? hit = HitTestBox(e.GetPosition(this));
        if (hit is null)
            return;

        SelectedNode = hit.Node;
        NodeContextRequested?.Invoke(this, hit.Node);
    }
}