using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using QuickFileWheel.Core;

namespace QuickFileWheel.Controls;

/// <summary>
/// Custom vector radial menu wheel replicating the rounded separated sector geometry,
/// translucent dark palette, polar hover hit-testing, and center info circle.
/// </summary>
public sealed class RadialWheelControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items),
        typeof(IReadOnlyList<IFileConverter>),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsChanged));

    public static readonly DependencyProperty HoveredIndexProperty = DependencyProperty.Register(
        nameof(HoveredIndex),
        typeof(int),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender, OnHoveredIndexChanged));

    public static readonly DependencyProperty CenterFallbackTitleProperty = DependencyProperty.Register(
        nameof(CenterFallbackTitle),
        typeof(string),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata("QuickFileWheel", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterFallbackDescriptionProperty = DependencyProperty.Register(
        nameof(CenterFallbackDescription),
        typeof(string),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata("Отмена", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OuterBackdropRadiusProperty = DependencyProperty.Register(
        nameof(OuterBackdropRadius),
        typeof(double),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(172.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryParameterChanged));

    public static readonly DependencyProperty SectorOuterRadiusProperty = DependencyProperty.Register(
        nameof(SectorOuterRadius),
        typeof(double),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(165.0, FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryParameterChanged));

    public static readonly DependencyProperty SectorInnerRadiusProperty = DependencyProperty.Register(
        nameof(SectorInnerRadius),
        typeof(double),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(70.0, FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryParameterChanged));

    public static readonly DependencyProperty CenterCircleRadiusProperty = DependencyProperty.Register(
        nameof(CenterCircleRadius),
        typeof(double),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(62.0, FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryParameterChanged));

    public static readonly DependencyProperty SectorGapProperty = DependencyProperty.Register(
        nameof(SectorGap),
        typeof(double),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryParameterChanged));

    public static readonly DependencyProperty SectorCornerRadiusProperty = DependencyProperty.Register(
        nameof(SectorCornerRadius),
        typeof(double),
        typeof(RadialWheelControl),
        new FrameworkPropertyMetadata(11.0, FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryParameterChanged));

    private static readonly Color WheelBackdropColor = Color.FromArgb(0xE6, 0x2A, 0x2A, 0x2D);
    private static readonly Color WheelBorderColor = Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF);
    private static readonly Color CenterFillColor = Color.FromArgb(0xEC, 0x38, 0x38, 0x3A);
    private static readonly Color CenterBorderColor = Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF);
    private static readonly Color InactiveSectorColor = Color.FromArgb(0xDC, 0x35, 0x35, 0x38);
    private static readonly Color ActiveSectorColor = Color.FromArgb(0xEB, 0xA6, 0xA5, 0xA1);
    private static readonly Color InactiveTextColor = Color.FromRgb(0xF0, 0xF0, 0xF0);
    private static readonly Color ActiveTextColor = Color.FromRgb(0x16, 0x16, 0x16);
    private static readonly Color CenterTitleColor = Color.FromRgb(0xF3, 0xF3, 0xF3);
    private static readonly Color CenterDescriptionColor = Color.FromRgb(0x9E, 0x9E, 0xA4);

    private static readonly Brush WheelBackdropBrush = CreateFrozenBrush(WheelBackdropColor);
    private static readonly Pen WheelBorderPen = CreateFrozenPen(WheelBorderColor, 1.0);
    private static readonly Brush CenterFillBrush = CreateFrozenBrush(CenterFillColor);
    private static readonly Pen CenterBorderPen = CreateFrozenPen(CenterBorderColor, 1.0);
    private static readonly Brush CenterTitleBrush = CreateFrozenBrush(CenterTitleColor);
    private static readonly Brush CenterDescriptionBrush = CreateFrozenBrush(CenterDescriptionColor);
    private static readonly Typeface WheelTypeface = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface CenterDescriptionTypeface = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly List<Geometry> _sectorGeometries = [];
    private double[] _hoverWeights = [];
    private bool _isAnimating;
    private DateTime _lastRenderTimeUtc;

    public RadialWheelControl()
    {
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        Unloaded += OnUnloaded;
    }

    public event EventHandler<IFileConverter>? SectorClicked;
    public event EventHandler? CenterClicked;
    public event EventHandler<IFileConverter?>? HoveredConverterChanged;

    public IReadOnlyList<IFileConverter>? Items
    {
        get => (IReadOnlyList<IFileConverter>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public int HoveredIndex
    {
        get => (int)GetValue(HoveredIndexProperty);
        set => SetValue(HoveredIndexProperty, value);
    }

    public string CenterFallbackTitle
    {
        get => (string)GetValue(CenterFallbackTitleProperty);
        set => SetValue(CenterFallbackTitleProperty, value);
    }

    public string CenterFallbackDescription
    {
        get => (string)GetValue(CenterFallbackDescriptionProperty);
        set => SetValue(CenterFallbackDescriptionProperty, value);
    }

    public double OuterBackdropRadius
    {
        get => (double)GetValue(OuterBackdropRadiusProperty);
        set => SetValue(OuterBackdropRadiusProperty, value);
    }

    public double SectorOuterRadius
    {
        get => (double)GetValue(SectorOuterRadiusProperty);
        set => SetValue(SectorOuterRadiusProperty, value);
    }

    public double SectorInnerRadius
    {
        get => (double)GetValue(SectorInnerRadiusProperty);
        set => SetValue(SectorInnerRadiusProperty, value);
    }

    public double CenterCircleRadius
    {
        get => (double)GetValue(CenterCircleRadiusProperty);
        set => SetValue(CenterCircleRadiusProperty, value);
    }

    public double SectorGap
    {
        get => (double)GetValue(SectorGapProperty);
        set => SetValue(SectorGapProperty, value);
    }

    public double SectorCornerRadius
    {
        get => (double)GetValue(SectorCornerRadiusProperty);
        set => SetValue(SectorCornerRadiusProperty, value);
    }

    public IFileConverter? HoveredConverter
    {
        get
        {
            var items = Items;
            int idx = HoveredIndex;
            if (items is null || idx < 0 || idx >= items.Count)
            {
                return null;
            }

            return items[idx];
        }
    }

    public void UpdateHoverFromMouse()
    {
        if (!IsLoaded)
        {
            return;
        }

        UpdateHoverForPoint(Mouse.GetPosition(this));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double diameter = (OuterBackdropRadius * 2.0) + 4.0;
        return new Size(diameter, diameter);
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
    {
        // Restrict hit-testing strictly to the circular wheel so surrounding transparent window area stays click-through.
        Point center = GetCenter();
        Vector delta = hitTestParameters.HitPoint - center;
        if (delta.Length <= OuterBackdropRadius + 1.0)
        {
            return new PointHitTestResult(this, hitTestParameters.HitPoint);
        }

        return null!;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdateHoverForPoint(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HoveredIndex = -1;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        Point pos = e.GetPosition(this);
        UpdateHoverForPoint(pos);

        Point center = GetCenter();
        double distance = (pos - center).Length;

        if (distance <= CenterCircleRadius)
        {
            e.Handled = true;
            CenterClicked?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (HoveredConverter is { } converter)
        {
            e.Handled = true;
            SectorClicked?.Invoke(this, converter);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        Point center = GetCenter();
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 1. Outer translucent circular wheel backdrop
        dc.DrawEllipse(WheelBackdropBrush, WheelBorderPen, center, OuterBackdropRadius, OuterBackdropRadius);

        // 2. Sectors + labels
        var items = Items;
        if (items is not null && items.Count > 0)
        {
            EnsureSectorGeometryCache(items.Count);

            int count = items.Count;
            double sectorStepDeg = 360.0 / count;
            double textRadius = (SectorInnerRadius + SectorOuterRadius) * 0.5;

            for (int i = 0; i < count; i++)
            {
                double weight = i < _hoverWeights.Length ? _hoverWeights[i] : (i == HoveredIndex ? 1.0 : 0.0);
                var sectorBrush = new SolidColorBrush(LerpColor(InactiveSectorColor, ActiveSectorColor, weight));
                sectorBrush.Freeze();

                dc.DrawGeometry(sectorBrush, null, _sectorGeometries[i]);

                var labelBrush = new SolidColorBrush(LerpColor(InactiveTextColor, ActiveTextColor, weight));
                labelBrush.Freeze();

                DrawSectorLabel(dc, items[i].ShortLabel, center, textRadius, i * sectorStepDeg, count, labelBrush, pixelsPerDip);
            }
        }

        // 3. Center circle + title & description
        dc.DrawEllipse(CenterFillBrush, CenterBorderPen, center, CenterCircleRadius, CenterCircleRadius);
        DrawCenterContent(dc, center, pixelsPerDip);
    }

    private void DrawSectorLabel(
        DrawingContext dc,
        string label,
        Point center,
        double radius,
        double angleDegFromTop,
        int sectorCount,
        Brush textBrush,
        double pixelsPerDip)
    {
        double angleRad = (angleDegFromTop - 90.0) * (Math.PI / 180.0);
        Point labelPoint = new(
            center.X + (radius * Math.Cos(angleRad)),
            center.Y + (radius * Math.Sin(angleRad)));

        // Tangential rotation keeping lower-half labels upright (matching reference: ZIP 0°, 7Z +72°, TAR.GZ -36°, TAR.XZ +36°, TAR -72°).
        double normalized = NormalizeSignedDegrees(angleDegFromTop);
        double rotationDeg = normalized switch
        {
            > 90.0 => normalized - 180.0,
            < -90.0 => normalized + 180.0,
            _ => normalized
        };

        double fontSize = sectorCount >= 8 ? 11.5 : 13.0;
        var formatted = new FormattedText(
            label,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            WheelTypeface,
            fontSize,
            textBrush,
            pixelsPerDip)
        {
            MaxTextWidth = Math.Max(48.0, (SectorOuterRadius - SectorInnerRadius) * 1.15),
            TextAlignment = TextAlignment.Center,
            Trimming = TextTrimming.CharacterEllipsis
        };

        dc.PushTransform(new RotateTransform(rotationDeg, labelPoint.X, labelPoint.Y));
        dc.DrawText(formatted, new Point(labelPoint.X - (formatted.MaxTextWidth / 2.0), labelPoint.Y - (formatted.Height / 2.0)));
        dc.Pop();
    }

    private void DrawCenterContent(DrawingContext dc, Point center, double pixelsPerDip)
    {
        IFileConverter? active = HoveredConverter;
        string title = active?.ShortLabel ?? CenterFallbackTitle;
        string description = active?.Description ?? CenterFallbackDescription;

        double maxWidth = Math.Max(70.0, (CenterCircleRadius * 2.0) - 20.0);

        var titleText = new FormattedText(
            title,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            WheelTypeface,
            13.5,
            CenterTitleBrush,
            pixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            MaxLineCount = 1,
            TextAlignment = TextAlignment.Center,
            Trimming = TextTrimming.CharacterEllipsis
        };

        var descText = new FormattedText(
            description,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            CenterDescriptionTypeface,
            11.0,
            CenterDescriptionBrush,
            pixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            MaxLineCount = 2,
            TextAlignment = TextAlignment.Center,
            Trimming = TextTrimming.CharacterEllipsis
        };

        const double lineSpacing = 3.0;
        double totalHeight = titleText.Height + lineSpacing + descText.Height;
        double topY = center.Y - (totalHeight / 2.0);
        double leftX = center.X - (maxWidth / 2.0);

        dc.DrawText(titleText, new Point(leftX, topY));
        dc.DrawText(descText, new Point(leftX, topY + titleText.Height + lineSpacing));
    }

    private void UpdateHoverForPoint(Point pos)
    {
        var items = Items;
        if (items is null || items.Count == 0)
        {
            HoveredIndex = -1;
            return;
        }

        Point center = GetCenter();
        double dx = pos.X - center.X;
        double dy = pos.Y - center.Y;
        double r = Math.Sqrt((dx * dx) + (dy * dy));

        if (r < SectorInnerRadius - 4.0 || r > OuterBackdropRadius)
        {
            HoveredIndex = -1;
            return;
        }

        double angleDegFromTop = (Math.Atan2(dy, dx) * (180.0 / Math.PI)) + 90.0;
        angleDegFromTop = ((angleDegFromTop % 360.0) + 360.0) % 360.0;

        double step = 360.0 / items.Count;
        double shifted = (angleDegFromTop + (step * 0.5)) % 360.0;
        int index = Math.Clamp((int)(shifted / step), 0, items.Count - 1);

        HoveredIndex = index;
    }

    private void EnsureSectorGeometryCache(int count)
    {
        if (_sectorGeometries.Count == count)
        {
            return;
        }

        RebuildSectorGeometries();
    }

    private void RebuildSectorGeometries()
    {
        _sectorGeometries.Clear();

        var items = Items;
        int count = items?.Count ?? 0;
        if (count == 0)
        {
            _hoverWeights = [];
            return;
        }

        if (_hoverWeights.Length != count)
        {
            _hoverWeights = new double[count];
            if (HoveredIndex >= 0 && HoveredIndex < count)
            {
                _hoverWeights[HoveredIndex] = 1.0;
            }
        }

        Point center = GetCenter();
        if (count == 1)
        {
            var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
            group.Children.Add(new EllipseGeometry(center, SectorOuterRadius, SectorOuterRadius));
            group.Children.Add(new EllipseGeometry(center, SectorInnerRadius, SectorInnerRadius));
            group.Freeze();
            _sectorGeometries.Add(group);
            return;
        }

        double sectorAngle = 2.0 * Math.PI / count;
        for (int i = 0; i < count; i++)
        {
            double centerAngle = (-Math.PI / 2.0) + (i * sectorAngle);
            _sectorGeometries.Add(BuildRoundedAnnularSector(center, centerAngle, sectorAngle * 0.5));
        }
    }

    private Geometry BuildRoundedAnnularSector(Point center, double centerAngle, double halfAlpha)
    {
        double rOut = SectorOuterRadius;
        double rIn = SectorInnerRadius;
        double h = SectorGap * 0.5;
        double rc = Math.Min(SectorCornerRadius, (rOut - rIn) * 0.45);

        double maxFactor = Math.Sin(halfAlpha) * 0.94;
        if ((h + rc) > maxFactor * (rIn + rc))
        {
            if (maxFactor * rIn > h)
            {
                rc = Math.Max(0.0, ((maxFactor * rIn) - h) / (1.0 - maxFactor));
            }
            else
            {
                h = maxFactor * rIn * 0.65;
                rc = 0.0;
            }
        }

        double deltaOut = Math.Asin(Math.Clamp((h + rc) / (rOut - rc), 0.0, 0.999));
        double deltaIn = Math.Asin(Math.Clamp((h + rc) / (rIn + rc), 0.0, 0.999));

        double phiOut = Math.Max(0.001, halfAlpha - deltaOut);
        double phiIn = Math.Max(0.001, halfAlpha - deltaIn);

        Point Polar(double r, double a) => new(r * Math.Cos(a), r * Math.Sin(a));

        double sinA = Math.Sin(halfAlpha);
        double cosA = Math.Cos(halfAlpha);

        Point pOuterRight = Polar(rOut, phiOut);
        Point pOuterLeft = new(pOuterRight.X, -pOuterRight.Y);

        Point cRightOut = Polar(rOut - rc, phiOut);
        Point pRightSideOut = new(cRightOut.X - (rc * sinA), cRightOut.Y + (rc * cosA));
        Point pLeftSideOut = new(pRightSideOut.X, -pRightSideOut.Y);

        Point cRightIn = Polar(rIn + rc, phiIn);
        Point pRightSideIn = new(cRightIn.X - (rc * sinA), cRightIn.Y + (rc * cosA));
        Point pLeftSideIn = new(pRightSideIn.X, -pRightSideIn.Y);

        Point pInnerRight = Polar(rIn, phiIn);
        Point pInnerLeft = new(pInnerRight.X, -pInnerRight.Y);

        double cosRot = Math.Cos(centerAngle);
        double sinRot = Math.Sin(centerAngle);
        Point Transform(Point local) => new(
            center.X + (local.X * cosRot) - (local.Y * sinRot),
            center.Y + (local.X * sinRot) + (local.Y * cosRot));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(Transform(pOuterLeft), isFilled: true, isClosed: true);
            ctx.ArcTo(Transform(pOuterRight), new Size(rOut, rOut), 0.0, (2.0 * phiOut) > Math.PI, SweepDirection.Clockwise, true, false);
            if (rc > 0.2)
            {
                ctx.ArcTo(Transform(pRightSideOut), new Size(rc, rc), 0.0, false, SweepDirection.Clockwise, true, false);
            }
            ctx.LineTo(Transform(pRightSideIn), true, false);
            if (rc > 0.2)
            {
                ctx.ArcTo(Transform(pInnerRight), new Size(rc, rc), 0.0, false, SweepDirection.Clockwise, true, false);
            }
            ctx.ArcTo(Transform(pInnerLeft), new Size(rIn, rIn), 0.0, (2.0 * phiIn) > Math.PI, SweepDirection.Counterclockwise, true, false);
            if (rc > 0.2)
            {
                ctx.ArcTo(Transform(pLeftSideIn), new Size(rc, rc), 0.0, false, SweepDirection.Clockwise, true, false);
            }
            ctx.LineTo(Transform(pLeftSideOut), true, false);
            if (rc > 0.2)
            {
                ctx.ArcTo(Transform(pOuterLeft), new Size(rc, rc), 0.0, false, SweepDirection.Clockwise, true, false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private Point GetCenter()
    {
        double size = (OuterBackdropRadius * 2.0) + 4.0;
        double width = ActualWidth > 0 ? ActualWidth : size;
        double height = ActualHeight > 0 ? ActualHeight : size;
        return new Point(width * 0.5, height * 0.5);
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (RadialWheelControl)d;
        control._sectorGeometries.Clear();
        control._hoverWeights = new double[control.Items?.Count ?? 0];
        control.HoveredIndex = -1;
        control.UpdateHoverFromMouse();
        control.InvalidateVisual();
    }

    private static void OnGeometryParameterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (RadialWheelControl)d;
        control._sectorGeometries.Clear();
        control.InvalidateVisual();
    }

    private static void OnHoveredIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (RadialWheelControl)d;
        if (!control.IsLoaded)
        {
            for (int i = 0; i < control._hoverWeights.Length; i++)
            {
                control._hoverWeights[i] = i == control.HoveredIndex ? 1.0 : 0.0;
            }
            control.InvalidateVisual();
        }
        else
        {
            control.StartHoverAnimation();
        }

        control.HoveredConverterChanged?.Invoke(control, control.HoveredConverter);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopHoverAnimation();
    }

    private void StartHoverAnimation()
    {
        if (!_isAnimating && IsLoaded)
        {
            _isAnimating = true;
            _lastRenderTimeUtc = DateTime.UtcNow;
            CompositionTarget.Rendering += OnCompositionTargetRendering;
        }
    }

    private void StopHoverAnimation()
    {
        if (_isAnimating)
        {
            _isAnimating = false;
            CompositionTarget.Rendering -= OnCompositionTargetRendering;
        }
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _lastRenderTimeUtc).TotalSeconds, 0.001, 0.05);
        _lastRenderTimeUtc = now;

        // Smooth ~85ms exponential easing toward target hover weights.
        double alpha = 1.0 - Math.Exp(-dt * 28.0);
        bool anyMoving = false;

        for (int i = 0; i < _hoverWeights.Length; i++)
        {
            double target = i == HoveredIndex ? 1.0 : 0.0;
            double diff = target - _hoverWeights[i];
            if (Math.Abs(diff) < 0.008)
            {
                _hoverWeights[i] = target;
            }
            else
            {
                _hoverWeights[i] += diff * alpha;
                anyMoving = true;
            }
        }

        InvalidateVisual();

        if (!anyMoving)
        {
            StopHoverAnimation();
        }
    }

    private static double NormalizeSignedDegrees(double deg)
    {
        double normalized = ((deg % 360.0) + 360.0) % 360.0;
        return normalized > 180.0 ? normalized - 360.0 : normalized;
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (byte)Math.Round(from.A + ((to.A - from.A) * clamped)),
            (byte)Math.Round(from.R + ((to.R - from.R) * clamped)),
            (byte)Math.Round(from.G + ((to.G - from.G) * clamped)),
            (byte)Math.Round(from.B + ((to.B - from.B) * clamped)));
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var pen = new Pen(CreateFrozenBrush(color), thickness);
        pen.Freeze();
        return pen;
    }
}
