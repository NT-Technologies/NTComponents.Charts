using Microsoft.AspNetCore.Components;
using SkiaSharp;
using System.Numerics;
using NTComponents.Charts;
using NTComponents.Charts.Core.Series;

namespace NTComponents.Charts.Core.Axes;

/// <summary>
///     Represents the Y axis of a chart that displays data of type <typeparamref name="TData"/>.
/// </summary>
/// <typeparam name="TData">The type of data items used in the chart.</typeparam>
public interface INTYAxis<TData> : INTAxis<TData> where TData : class {
    /// <summary>
    ///     Gets the absolute minimum value allowed for the axis range.
    /// </summary>
    decimal? AbsoluteMinimum { get; }

    /// <summary>
    ///     Formats a Y value the way the axis labels its ticks.
    /// </summary>
    /// <param name="value">The Y value to format.</param>
    /// <returns>The formatted label text.</returns>
    string FormatValue(decimal value);

    /// <summary>Gets the default Y axis configuration for the chart.</summary>
    static abstract INTYAxis<TData> Default { get; }
}

/// <summary>
///     Options for the Y axis of a cartesian chart.
/// </summary>
public class NTYAxisOptions<TData, TAxisValue> : NTAxisOptions<TData>, INTYAxis<TData>
    where TData : class where TAxisValue : INumberBase<TAxisValue> {

    private SKPaint? _textPaint;
    private SKPaint? _titlePaint;
    private SKPaint? _linePaint;
    private SKPaint? _gridLinePaint;
    private SKFont? _textFont;
    private SKFont? _titleFont;
    private readonly List<AxisTick> _cachedTicks = [];
    private AxisCacheKey? _cacheKey;
    private float _measuredLabelWidth;
    private float _titleWidth;

    /// <summary>Gets the default Y axis configuration for the chart.</summary>
    public static INTYAxis<TData> Default { get; } = new NTYAxisOptions<TData, TAxisValue>(_ => TAxisValue.Zero);

    /// <summary>
    ///     Initializes a new instance of the <see cref="NTYAxisOptions{TData, TAxisValue}"/> class.
    /// </summary>
    public NTYAxisOptions() { }

    internal NTYAxisOptions(Func<TData, TAxisValue> valueSelector) {
        ValueSelector = valueSelector;
    }

    /// <summary>
    ///     Gets or sets the selector that extracts the Y axis value from a data item.
    /// </summary>
    [Parameter, EditorRequired]
    public Func<TData, TAxisValue> ValueSelector { get; set; } = default!;

    /// <summary>
    ///     Gets or sets the absolute minimum value allowed for the axis range and rendered points.
    /// </summary>
    [Parameter]
    public decimal? AbsoluteMinimum { get; set; }

    /// <summary>
    ///     Gets or sets whether horizontal grid lines are rendered at each Y-axis tick.
    /// </summary>
    [Parameter]
    public bool ShowGridLines { get; set; } = true;

    /// <summary>
    ///     Gets or sets the color used for Y-axis grid lines.
    /// </summary>
    [Parameter]
    public NTColor GridLineColor { get; set; } = NTColor.OutlineVariant;

    /// <summary>
    ///     Gets or sets a function that turns a tick value into its label, for example a row number into a month name. Takes
    ///     precedence over <see cref="NTAxisOptions{TData}.LabelFormat"/>. Heat map rows and tooltips use it too.
    /// </summary>
    [Parameter]
    public Func<TAxisValue, string>? LabelFormatter { get; set; }

    /// <inheritdoc />
    public override void Dispose() {
        _textPaint?.Dispose();
        _titlePaint?.Dispose();
        _linePaint?.Dispose();
        _gridLinePaint?.Dispose();
        _textFont?.Dispose();
        _titleFont?.Dispose();
        Chart.UnregisterAxis(this);
        base.Dispose();
    }

    /// <inheritdoc />
    public override void Invalidate() {
        _cacheKey = null;
        _cachedTicks.Clear();
        _measuredLabelWidth = 0f;
        _titleWidth = 0f;
    }

    /// <inheritdoc />
    protected override void OnInitialized() {
        base.OnInitialized();
        Chart.RegisterAxis(this);
    }

    private bool IsSecondary(IChart<TData> chart) => ReferenceEquals(chart.SecondaryYAxis, this);

    /// <inheritdoc />
    public override SKRect Measure(NTRenderContext context, SKRect renderArea) {
        if (!Visible) {
            return renderArea;
        }

        InitializePaints(context);
        BuildTicks(context, renderArea.Height);

        var axisPadding = 10 * context.Density;
        _titleWidth = string.IsNullOrWhiteSpace(Title) ? 0 : (_titleFont!.Size + (8 * context.Density));
        var totalAxisWidth = _measuredLabelWidth + _titleWidth + axisPadding;

        return IsSecondary(Chart)
            ? new SKRect(renderArea.Left, renderArea.Top, renderArea.Right - totalAxisWidth, renderArea.Bottom)
            : new SKRect(renderArea.Left + totalAxisWidth, renderArea.Top, renderArea.Right, renderArea.Bottom);
    }

    /// <inheritdoc />
    public override SKRect Render(NTRenderContext context, SKRect renderArea) {
        if (!Visible) {
            return renderArea;
        }

        InitializePaints(context);
        BuildTicks(context, context.PlotArea.Height);
        var (yMin, yMax) = Chart.GetYRange(this, true);

        var canvas = context.Canvas;
        var plotArea = context.PlotArea;
        var isSecondary = IsSecondary(Chart);
        var xLine = isSecondary ? plotArea.Right : plotArea.Left;
        var suppressGridLinesForHorizontalBars = HasGridlessSeriesForCurrentAxis();

        canvas.DrawLine(xLine, plotArea.Top, xLine, plotArea.Bottom, _linePaint);

        TruncatedLabels.Clear();
        foreach (var tick in _cachedTicks) {
            var y = ScaleYForAxis(tick.Value, yMin, yMax, plotArea);
            if (y < plotArea.Top - context.Density || y > plotArea.Bottom + context.Density) {
                continue;
            }

            if (ShowGridLines && !suppressGridLinesForHorizontalBars) {
                canvas.DrawLine(plotArea.Left, y, plotArea.Right, y, _gridLinePaint);
            }

            var anchor = new SKPoint(xLine + ((isSecondary ? 8 : -8) * context.Density), y + (4 * context.Density));
            if (isSecondary) {
                canvas.DrawLine(xLine, y, xLine + (NTChartTokens.AxisTickLength * context.Density), y, _linePaint);
                canvas.DrawText(tick.Shown, anchor.X, anchor.Y, SKTextAlign.Left, _textFont, _textPaint);
            }
            else {
                canvas.DrawLine(xLine - (NTChartTokens.AxisTickLength * context.Density), y, xLine, y, _linePaint);
                canvas.DrawText(tick.Shown, anchor.X, anchor.Y, SKTextAlign.Right, _textFont, _textPaint);
            }

            if (tick.Shown != tick.Label) {
                var width = _textFont!.MeasureText(tick.Shown, out var bounds);
                var left = isSecondary ? 0f : -width;
                TruncatedLabels.Add((anchor, 0f, new SKRect(left, bounds.Top, left + width, bounds.Bottom), tick.Label));
            }
        }

        if (!string.IsNullOrWhiteSpace(Title)) {
            var centerY = plotArea.Top + (plotArea.Height / 2);
            var titleTickPadding = 12 * context.Density;
            canvas.Save();
            if (isSecondary) {
                var titleX = plotArea.Right + (8 * context.Density) + _measuredLabelWidth + (4 * context.Density);
                canvas.RotateDegrees(90, titleX, centerY);
                canvas.DrawText(Title, titleX, centerY, SKTextAlign.Center, _titleFont, _titlePaint);
            }
            else {
                var titleX = plotArea.Left - _measuredLabelWidth - titleTickPadding;
                canvas.RotateDegrees(-90, titleX, centerY);
                canvas.DrawText(Title, titleX, centerY, SKTextAlign.Center, _titleFont, _titlePaint);
            }
            canvas.Restore();
        }

        return renderArea;
    }

    private void BuildTicks(NTRenderContext context, float plotHeight) {
        var (min, max) = Chart.GetYRange(this, true);
        var key = new AxisCacheKey(
            Math.Round((double)min, 6),
            Math.Round((double)max, 6),
            Scale,
            Math.Round(plotHeight, 2),
            Math.Round(context.Density, 3),
            AxisFontSize,
            LabelFormat,
            Title,
            TitleFontSize,
            IsSecondary(Chart),
            MaxLabelWidth,
            LabelFormatter,
            // The chart rebuilds this list whenever its data changes, so its identity tracks the heat map rows.
            HasHeatMapForCurrentAxis() ? Chart.GetAllYValues() : null);

        if (_cacheKey.HasValue && _cacheKey.Value.Equals(key)) {
            return;
        }

        _cacheKey = key;
        _cachedTicks.Clear();
        _measuredLabelWidth = 0;

        var horizontalCategoryLabels = GetHorizontalCategoryLabels();
        if (horizontalCategoryLabels is { Count: > 0 }) {
            BuildHorizontalCategoryTicks(horizontalCategoryLabels);
        }
        else if (GetHeatMapRows() is { Count: > 0 } rows) {
            BuildRowTicks(rows, min, max, plotHeight, context.Density);
        }
        else if (Scale == NTAxisScale.Logarithmic) {
            BuildLogTicks(min, max);
        }
        else {
            BuildLinearTicks(min, max, plotHeight, context.Density);
        }

        var maxLabelWidth = (MaxLabelWidth ?? float.PositiveInfinity) * context.Density;
        for (var i = 0; i < _cachedTicks.Count; i++) {
            var shown = NTLabelText.Ellipsize(_textFont!, _cachedTicks[i].Label, maxLabelWidth);
            _cachedTicks[i] = _cachedTicks[i] with { Shown = shown };
            _textFont!.MeasureText(shown, out var bounds);
            _measuredLabelWidth = Math.Max(_measuredLabelWidth, bounds.Width);
        }
    }

    private List<string>? GetHorizontalCategoryLabels() {
        if (Chart is not NTChart<TData> ntChart) {
            return null;
        }

        var useSecondaryAxis = IsSecondary(Chart);
        var horizontalSeries = ntChart.Series
            .OfType<NTBarSeries<TData>>()
            .Where(s => s.IsEffectivelyVisible
                        && s.Orientation == NTChartOrientation.Horizontal
                        && s.UseSecondaryYAxis == useSecondaryAxis)
            .ToList();

        if (horizontalSeries.Count == 0) {
            return null;
        }

        // Use first visible horizontal bar series as the category source.
        var sourceSeries = horizontalSeries[0];
        var labels = sourceSeries.Data
            .Select(d => sourceSeries.XValue(d)?.ToString() ?? string.Empty)
            .ToList();

        return labels.Count > 0 ? labels : null;
    }

    private bool HasHeatMapForCurrentAxis() => Chart is NTChart<TData> ntChart && ntChart.Series.Any(s => s is NTHeatMapSeries<TData> { IsEffectivelyVisible: true } heatMap && heatMap.UseSecondaryYAxis == IsSecondary(Chart));

    private List<decimal>? GetHeatMapRows() {
        if (Chart is not NTChart<TData> ntChart) {
            return null;
        }

        var useSecondaryAxis = IsSecondary(Chart);
        var rows = new SortedSet<decimal>();
        foreach (var heatMap in ntChart.Series.OfType<NTHeatMapSeries<TData>>().Where(s => s.IsEffectivelyVisible && s.UseSecondaryYAxis == useSecondaryAxis)) {
            rows.UnionWith(heatMap.RowValues);
        }

        return rows.Count > 0 ? [.. rows] : null;
    }

    // One tick per heat map row; rows closer together than a label line are labeled every step-th row.
    private void BuildRowTicks(List<decimal> rows, decimal min, decimal max, float plotHeight, float density) {
        var range = max - min;
        var rowSpacing = range <= 0 ? plotHeight : (float)(NTSeriesGeometry.MinGap(rows) / range) * plotHeight;
        var step = Math.Max(1, (int)Math.Ceiling((_textFont!.Size + (4 * density)) / Math.Max(1f, rowSpacing)));
        for (var i = 0; i < rows.Count; i += step) {
            _cachedTicks.Add(new AxisTick(rows[i], FormatLabel(rows[i])));
        }
    }

    private bool HasGridlessSeriesForCurrentAxis() {
        if (Chart is not NTChart<TData> ntChart) {
            return false;
        }

        var useSecondaryAxis = IsSecondary(Chart);
        return ntChart.Series
            .OfType<NTCartesianSeries<TData>>()
            .Any(s => s.IsEffectivelyVisible
                      && s.UseSecondaryYAxis == useSecondaryAxis
                      && (s is NTHeatMapSeries<TData> || s is NTBarSeries<TData> { Orientation: NTChartOrientation.Horizontal }));
    }

    private void BuildHorizontalCategoryTicks(List<string> labels) {
        for (var i = 0; i < labels.Count; i++) {
            _cachedTicks.Add(new AxisTick(i, labels[i]));
        }
    }

    private void BuildLinearTicks(decimal min, decimal max, float plotHeight, float density) {
        if (max < min) {
            (min, max) = (max, min);
        }

        if (max == min) {
            var delta = Math.Abs(min) > 1 ? Math.Abs(min * 0.01m) : 1m;
            min -= delta;
            max += delta;
        }

        if (UsesIntegralTicks()) {
            BuildIntegralTicks(min, max, plotHeight, density);
            return;
        }

        var targetTicks = Math.Max(2, (int)(plotHeight / Math.Max(24f, _textFont!.Size + (8 * density))));
        var spacing = (decimal)CalculateNiceSpacing((double)min, (double)max, targetTicks);
        if (spacing <= 0) {
            AddDistinctTick(min);
            AddDistinctTick(max);
            return;
        }

        // A label format coarser than the spacing (N0 across 0 to 1) repeats labels, so widen the spacing until they differ
        // rather than dropping repeats, which would put a label on the wrong gridline.
        while (!TryAddLinearTicks(min, max, spacing) && spacing < max - min) {
            spacing = (decimal)NextNiceSpacing((double)spacing);
        }

        if (_cachedTicks.Count == 0) {
            AddDistinctTick(min);
            AddDistinctTick(max);
        }

        void AddDistinctTick(decimal tickValue) {
            var label = FormatLabel(tickValue);
            if (_cachedTicks.Count > 0 && _cachedTicks[^1].Label == label) {
                return;
            }

            _cachedTicks.Add(new AxisTick(tickValue, label));
        }
    }

    // Fills the ticks at multiples of spacing; returns false as soon as two neighbors share a label.
    private bool TryAddLinearTicks(decimal min, decimal max, decimal spacing) {
        _cachedTicks.Clear();

        for (var tick = Math.Ceiling(min / spacing) * spacing; tick <= max + (spacing / 10000m); tick += spacing) {
            var label = FormatLabel(tick);
            if (_cachedTicks.Count > 0 && _cachedTicks[^1].Label == label) {
                return false;
            }

            _cachedTicks.Add(new AxisTick(tick, label));
        }

        return true;
    }

    // The next step in the 1, 2, 5, 10 sequence.
    private static double NextNiceSpacing(double spacing) {
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(spacing)));
        var residual = Math.Round(spacing / magnitude);
        return (residual < 2 ? 2 : residual < 5 ? 5 : 10) * magnitude;
    }

    private void BuildIntegralTicks(decimal min, decimal max, float plotHeight, float density) {
        var targetTicks = Math.Max(2, (int)(plotHeight / Math.Max(24f, _textFont!.Size + (8 * density))));
        var integralMin = (int)Math.Floor(min);
        var integralMax = (int)Math.Ceiling(max);

        var spacing = Math.Max(1, (int)Math.Ceiling(CalculateNiceSpacing(integralMin, integralMax, targetTicks)));
        var first = (int)(Math.Ceiling((decimal)integralMin / spacing) * spacing);
        var epsilon = Math.Max(1m, spacing / 10000m);

        for (var tick = first; tick <= integralMax + epsilon; tick += spacing) {
            if (tick < integralMin - epsilon) {
                continue;
            }

            _cachedTicks.Add(new AxisTick(tick, FormatLabel(tick)));
        }

        if (_cachedTicks.Count == 0) {
            _cachedTicks.Add(new AxisTick(integralMin, FormatLabel(integralMin)));
            if (integralMax != integralMin) {
                _cachedTicks.Add(new AxisTick(integralMax, FormatLabel(integralMax)));
            }
        }

        EnsureZeroTick(min, max);
    }

    private void BuildLogTicks(decimal min, decimal max) {
        var dMin = Math.Max(0.000001, (double)min);
        var dMax = Math.Max(dMin * 1.1, (double)max);

        var start = (int)Math.Floor(Math.Log10(dMin));
        var end = (int)Math.Ceiling(Math.Log10(dMax));

        for (var p = start; p <= end; p++) {
            var val = (decimal)Math.Pow(10, p);
            if (val < min || val > max) {
                continue;
            }
            AddDistinctTick(val);
        }

        if (_cachedTicks.Count == 0) {
            AddDistinctTick((decimal)dMin);
            AddDistinctTick((decimal)dMax);
        }

        void AddDistinctTick(decimal tickValue) {
            var label = FormatLabel(tickValue);
            if (_cachedTicks.Count > 0 && _cachedTicks[^1].Label == label) {
                return;
            }

            _cachedTicks.Add(new AxisTick(tickValue, label));
        }
    }

    private float ScaleYForAxis(decimal y, decimal min, decimal max, SKRect plotArea) {
        double t;

        if (Scale == NTAxisScale.Logarithmic) {
            var dMin = Math.Max(0.000001, (double)min);
            var dMax = Math.Max(dMin * 1.1, (double)max);
            var dy = Math.Max(dMin, (double)y);
            t = (Math.Log10(dy) - Math.Log10(dMin)) / (Math.Log10(dMax) - Math.Log10(dMin));
        }
        else {
            var range = max - min;
            if (range <= 0) {
                return plotArea.Bottom;
            }
            t = (double)((y - min) / range);
        }

        var (topPadding, bottomPadding) = GetVerticalRenderPadding(min);
        var bottom = plotArea.Bottom - bottomPadding;
        var height = plotArea.Height - topPadding - bottomPadding;
        return (float)(bottom - (t * height));
    }

    private void EnsureZeroTick(decimal min, decimal max) {
        if (min > 0m || max < 0m || _cachedTicks.Any(t => t.Value == 0m)) {
            return;
        }

        var zeroTick = new AxisTick(0m, FormatLabel(0m));
        var insertIndex = _cachedTicks.FindIndex(t => t.Value > 0m);
        if (insertIndex < 0) {
            _cachedTicks.Add(zeroTick);
        }
        else {
            _cachedTicks.Insert(insertIndex, zeroTick);
        }
    }

    private static (float Top, float Bottom) GetVerticalRenderPadding(decimal min) {
        const float topPadding = 3f;
        const float defaultBottomPadding = 3f;
        const float zeroFloorBottomPadding = 9f;

        return min == 0m
            ? (topPadding, zeroFloorBottomPadding)
            : (topPadding, defaultBottomPadding);
    }

    /// <inheritdoc />
    public string FormatValue(decimal value) => FormatLabel(value);

    private string FormatLabel(decimal value) {
        if (LabelFormatter is { } formatter) {
            return formatter(TAxisValue.CreateSaturating(value));
        }

        if (!string.IsNullOrEmpty(LabelFormat)) {
            try {
                if (LabelFormat.Contains("{0")) {
                    return string.Format(LabelFormat, value);
                }
                return value.ToString(LabelFormat);
            }
            catch {
                return value.ToString("G");
            }
        }

        return value.ToString("N2");
    }

    private static bool UsesIntegralTicks() {
        var type = Nullable.GetUnderlyingType(typeof(TAxisValue)) ?? typeof(TAxisValue);
        return type == typeof(byte) ||
               type == typeof(sbyte) ||
               type == typeof(short) ||
               type == typeof(ushort) ||
               type == typeof(int) ||
               type == typeof(uint) ||
               type == typeof(long) ||
               type == typeof(ulong);
    }

    private static double CalculateNiceSpacing(double min, double max, int targetTicks) {
        var range = Math.Abs(max - min);
        if (range <= 0 || targetTicks <= 1) {
            return 0;
        }

        var rough = range / (targetTicks - 1);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var residual = rough / magnitude;

        var nice = residual switch {
            <= 1 => 1,
            <= 2 => 2,
            <= 5 => 5,
            _ => 10
        };

        return nice * magnitude;
    }

    private void InitializePaints(NTRenderContext context) {
        _textPaint ??= new SKPaint {
            IsAntialias = true
        };
        _textPaint.Color = NTChartTokens.SecondaryTextColor(Chart);

        _titlePaint ??= new SKPaint {
            IsAntialias = true,
            Color = context.TextColor
        };
        _titlePaint.Color = context.TextColor;

        _linePaint ??= new SKPaint {
            StrokeWidth = context.Density,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        };
        _linePaint.Color = Chart.GetThemeColor(NTColor.Outline);
        _linePaint.StrokeWidth = context.Density;

        _gridLinePaint ??= new SKPaint {
            StrokeWidth = context.Density,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        };
        _gridLinePaint.Color = Chart.GetThemeColor(GridLineColor);
        _gridLinePaint.StrokeWidth = context.Density;

        _textFont ??= new SKFont(NTChartTokens.Typeface(NTTypography.BodySmall), AxisFontSize * context.Density);
        _textFont.Size = AxisFontSize * context.Density;

        _titleFont ??= new SKFont(NTChartTokens.Typeface(NTTypography.TitleSmall), TitleFontSize * context.Density);
        _titleFont.Size = TitleFontSize * context.Density;
    }

    // Shown is the drawn text: Label, or Label shortened to MaxLabelWidth.
    private readonly record struct AxisTick(decimal Value, string Label) {
        public string Shown { get; init; } = Label;
    }

    private readonly record struct AxisCacheKey(
        double Min,
        double Max,
        NTAxisScale Scale,
        double PlotHeight,
        double Density,
        float AxisFontSize,
        string? LabelFormat,
        string? Title,
        float TitleFontSize,
        bool IsSecondary,
        float? MaxLabelWidth,
        Func<TAxisValue, string>? LabelFormatter,
        List<object>? HeatMapRowsSource);
}
