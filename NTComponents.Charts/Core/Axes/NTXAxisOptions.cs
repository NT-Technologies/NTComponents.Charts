using Microsoft.AspNetCore.Components;
using SkiaSharp;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using NTComponents.Charts;
using NTComponents.Charts.Core.Series;

namespace NTComponents.Charts.Core.Axes;

/// <summary>
///     Options for the X axis of a cartesian chart.
/// </summary>
public class NTXAxisOptions<TData, TAxisType> : NTAxisOptions<TData>, INTXAxis<TData> where TData : class {

    /// <summary>Gets the default X axis configuration for the chart.</summary>
    public static INTXAxis<TData> Default { get; } = new NTXAxisOptions<TData, TAxisType>(_ => default!);

    /// <summary>
    ///     Initializes a new instance of the <see cref="NTXAxisOptions{TData, TAxisType}"/> class.
    /// </summary>
    public NTXAxisOptions() { }

    internal NTXAxisOptions(Func<TData, TAxisType> valueSelector) {
        ValueSelector = valueSelector;
    }

    /// <summary>
    ///     Gets or sets the selector that extracts the X axis value from a data item.
    /// </summary>
    [Parameter, EditorRequired]
    public Func<TData, TAxisType> ValueSelector { get; set; } = default!;

    /// <summary>
    ///     Gets or sets a function that turns an axis value into its tick label and tooltip header, for example a date into
    ///     "MMM yyyy". Takes precedence over <see cref="NTAxisOptions{TData}.LabelFormat"/>. Numeric ticks are converted to
    ///     <typeparamref name="TAxisType"/> first.
    /// </summary>
    [Parameter]
    public Func<TAxisType, string>? LabelFormatter { get; set; }

    // Whether TAxisType is a category type never changes for a closed generic type, so the reflection runs once.
    private static readonly bool IsCategoricalType = GetIsCategoricalType();

    // Horizontal bar charts flip axis roles: X becomes a value axis.
    /// <inheritdoc />
    public bool IsCategorical => IsCategoricalType && !(Chart is NTChart<TData> ntChart && ntChart.HasVisibleHorizontalBars());

    private static bool GetIsCategoricalType() {
        var type = typeof(TAxisType);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>)) {
            type = Nullable.GetUnderlyingType(type)!;
        }

        return !(type == typeof(DateTime) ||
                 type == typeof(DateTimeOffset) ||
                 type == typeof(DateOnly) ||
                 type == typeof(TimeOnly) ||
                 type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(INumberBase<>)));
    }

    /// <summary>
    ///     Gets or sets whether date/time values are automatically grouped when many data points are present.
    /// </summary>
    [Parameter]
    public bool EnableAutoDateGrouping { get; set; } = true;

    /// <summary>
    ///     Gets or sets the minimum number of data points required before automatic date grouping activates.
    ///     When zero, the threshold is derived from the available plot width.
    /// </summary>
    [Parameter]
    public int DateGroupingThreshold { get; set; }

    private readonly List<AxisTick> _cachedTicks = [];
    private AxisCacheKey? _cacheKey;
    private SKPaint _linePaint = default!;
    private float _rotation;
    private float _tickLabelHeight;
    private SKFont _textFont = default!;
    private SKPaint _textPaint = default!;
    private SKFont _titleFont = default!;
    private SKPaint _titlePaint = default!;
    private float? _titleHeight;
    private NTDateGroupingLevel _activeDateGroupingLevel = NTDateGroupingLevel.None;
    private readonly Dictionary<DateTickCacheKey, List<AxisTick>> _groupedDateTickCache = [];
    private const float RotatedLabelDegrees = -45f;
    // Labels that overflow their slot wrap onto two lines when the slot is at least this wide (dp); narrower slots rotate.
    private const float MinWrapWidth = 64f;
    private const int MaxWrapLines = 2;

    /// <inheritdoc />
    public override void Dispose() {
        _textPaint?.Dispose();
        _titlePaint?.Dispose();
        _linePaint?.Dispose();
        _textFont?.Dispose();
        _titleFont?.Dispose();
        Chart.UnregisterAxis(this);
        base.Dispose();
    }

    /// <inheritdoc />
    public override void Invalidate() {
        _cacheKey = null;
        _cachedTicks.Clear();
        _groupedDateTickCache.Clear();
        _rotation = 0f;
        _tickLabelHeight = 0f;
        _titleHeight = null;
        _activeDateGroupingLevel = NTDateGroupingLevel.None;
    }

    /// <inheritdoc />
    public override SKRect Measure(NTRenderContext context, SKRect renderArea) {
        if (!Visible) {
            return renderArea;
        }

        InitializePaints(context);
        _titleHeight = GetTitleHeight(context, _titleFont);

        BuildTicks(context, renderArea);

        var tickHeight = NTChartTokens.AxisTickLength * context.Density;
        var labelBottomPadding = GetTitleReservedHeight(context.Density);
        var labelBandBottom = renderArea.Bottom - labelBottomPadding;
        var labelBandTop = labelBandBottom - _tickLabelHeight;
        var axisY = labelBandTop - tickHeight;
        return new SKRect(renderArea.Left, renderArea.Top, renderArea.Right, axisY);
    }

    /// <inheritdoc />
    public override SKRect Render(NTRenderContext context, SKRect renderArea) {
        if (!Visible) {
            return renderArea;
        }

        InitializePaints(context);
        BuildTicks(context, renderArea);

        var plotArea = context.PlotArea;
        var tickHeight = NTChartTokens.AxisTickLength * context.Density;
        var axisY = plotArea.Bottom;
        var labelBandTop = axisY + tickHeight;

        context.Canvas.DrawLine(plotArea.Left, axisY, plotArea.Right, axisY, _linePaint);

        TruncatedLabels.Clear();
        foreach (var tick in _cachedTicks) {
            var x = Chart.ScaleX(tick.Value, plotArea);
            if (x < plotArea.Left - context.Density || x > plotArea.Right + context.Density) {
                continue;
            }

            context.Canvas.DrawLine(x, axisY, x, axisY + tickHeight, _linePaint);

            var labelLayout = GetTickLabelLayout(tick);
            var truncated = tick.Truncated;
            if (labelLayout.RotationDegrees != 0f && x + labelLayout.Bounds.Left < context.TotalArea.Left) {
                // A rotated label that runs off the left edge is shortened to fit rather than slid into its neighbors.
                var room = ((x - context.TotalArea.Left - (2 * context.Density)) / MathF.Cos(-RotatedLabelDegrees * MathF.PI / 180f)) - _textFont.Size;
                var fitted = NTLabelText.Ellipsize(_textFont, labelLayout.Lines[0], room);
                truncated |= fitted != labelLayout.Lines[0];
                labelLayout = GetTickLabelLayout(tick with { Lines = [fitted] });
            }
            var labelBounds = labelLayout.Bounds;
            var textBaseline = labelBandTop - labelBounds.Top;
            var textX = ClampLabelAnchorX(x, labelBounds, context.TotalArea, context.Density);
            if (labelLayout.RotationDegrees == 0f) {
                for (var i = 0; i < labelLayout.Lines.Length; i++) {
                    context.Canvas.DrawText(labelLayout.Lines[i], textX, textBaseline + (i * _textFont.Spacing), labelLayout.TextAlign, _textFont, _textPaint);
                }
            }
            else {
                context.Canvas.Save();
                context.Canvas.Translate(textX, textBaseline);
                context.Canvas.RotateDegrees(labelLayout.RotationDegrees);
                context.Canvas.DrawText(labelLayout.Lines[0], 0, 0, labelLayout.TextAlign, _textFont, _textPaint);
                context.Canvas.Restore();
            }

            if (truncated) {
                TruncatedLabels.Add((new SKPoint(textX, textBaseline), labelLayout.RotationDegrees, labelLayout.LocalBounds, tick.Label));
            }
        }

        if (!string.IsNullOrEmpty(Title)) {
            var titleY = renderArea.Bottom - (2 * context.Density);
            context.Canvas.DrawText(Title, plotArea.MidX, titleY, SKTextAlign.Center, _titleFont, _titlePaint);
        }

        return new SKRect(renderArea.Left, renderArea.Top, renderArea.Right, axisY);
    }

    /// <inheritdoc />
    protected override void OnInitialized() {
        base.OnInitialized();
        Chart.RegisterAxis(this);
    }

    private void BuildTicks(NTRenderContext context, SKRect renderArea) {
        var plotArea = renderArea;
        var (min, max) = Chart.GetXRange(this, true);
        // The chart rebuilds this list whenever its data changes, so its identity keys category labels exactly.
        var categories = IsCategorical ? Chart.GetAllXValues() : null;
        var usesIntegralTicks = !IsCategorical && !Chart.IsXAxisDateTime && UsesIntegralTicks();
        var key = new AxisCacheKey(
            IsCategorical,
            categories,
            Math.Round(min, 6),
            Math.Round(max, 6),
            Math.Round(plotArea.Width, 2),
            Math.Round(context.Density, 3),
            AxisFontSize,
            LabelFormat,
            Title,
            TitleFontSize,
            usesIntegralTicks,
            EnableAutoDateGrouping,
            DateGroupingThreshold,
            MaxLabelWidth,
            LabelFormatter);

        if (_cacheKey.HasValue && _cacheKey.Value.Equals(key)) {
            return;
        }

        // Grouped date ticks cache their label text, so a new format or formatter must rebuild them.
        if (_cacheKey is { } previous && (previous.LabelFormat != LabelFormat || !ReferenceEquals(previous.LabelFormatter, LabelFormatter))) {
            _groupedDateTickCache.Clear();
        }

        _cacheKey = key;
        _cachedTicks.Clear();
        _rotation = 0f;
        _tickLabelHeight = 0f;
        _activeDateGroupingLevel = NTDateGroupingLevel.None;

        if (IsCategorical) {
            BuildCategoricalTicks(context, plotArea, min, max);
        }
        else {
            BuildContinuousTicks(context, min, max, plotArea.Width, usesIntegralTicks);
        }
    }

    private void BuildCategoricalTicks(NTRenderContext context, SKRect plotArea, double min, double max) {
        var allX = Chart.GetAllXValues();
        if (allX.Count == 0) {
            return;
        }

        var start = Math.Max(0, (int)Math.Floor(Math.Min(min, max)));
        var end = Math.Min(allX.Count - 1, (int)Math.Ceiling(Math.Max(min, max)));
        if (end < start) {
            return;
        }

        var (maxLabelWidth, _) = MeasureSampleLabels(context, start, end, idx => FormatLabel(allX[idx], false));
        var gap = 5 * context.Density;
        var pixelsPerCategory = plotArea.Width / Math.Max(1, end - start);
        // Every category is labeled when the labels fit side by side or wrapped onto two lines. Otherwise they rotate,
        // and rotated labels only need one text height between them across the slant, so far more of them fit.
        var fits = maxLabelWidth + gap <= pixelsPerCategory;
        var wraps = !fits && pixelsPerCategory - gap >= MinWrapWidth * context.Density;
        var rotatedSpacing = _textFont.Size / MathF.Sin(-RotatedLabelDegrees * MathF.PI / 180f);
        var step = fits || wraps ? 1 : (int)Math.Min(end - start + 1, Math.Ceiling(rotatedSpacing / pixelsPerCategory));

        // Label every step-th category counted from the first, so panning keeps each label on its category.
        for (var i = start + ((step - (start % step)) % step); i <= end; i += step) {
            _cachedTicks.Add(new AxisTick(i, FormatLabel(allX[i], false)));
        }

        // The last category is always labeled unless that label would overlap the previous one.
        if (_cachedTicks.Count == 0 || (_cachedTicks[^1].Value != end && (end - _cachedTicks[^1].Value) * pixelsPerCategory >= rotatedSpacing)) {
            _cachedTicks.Add(new AxisTick(end, FormatLabel(allX[end], false)));
        }

        if (wraps) {
            FitTickLabels(pixelsPerCategory - gap, context.Density);
        }
        else if (!fits) {
            _rotation = RotatedLabelDegrees;
            FitTickLabels(null, context.Density);
        }

        UpdateTickLabelHeight(context);
    }

    // Wraps every tick label into wrapWidth, or, when null (rotated labels), shortens each to MaxLabelWidth.
    private void FitTickLabels(float? wrapWidth, float density) {
        var maxWidth = (MaxLabelWidth ?? float.PositiveInfinity) * density;
        for (var i = 0; i < _cachedTicks.Count; i++) {
            var tick = _cachedTicks[i];
            string[] lines = wrapWidth is { } width
                ? NTLabelText.Wrap(_textFont, tick.Label, width, MaxWrapLines)
                : [NTLabelText.Ellipsize(_textFont, tick.Label, maxWidth)];
            var truncated = lines[^1].EndsWith(NTLabelText.Ellipsis, StringComparison.Ordinal) && !tick.Label.EndsWith(NTLabelText.Ellipsis, StringComparison.Ordinal);
            _cachedTicks[i] = tick with { Lines = lines, Truncated = truncated };
        }
    }

    private void BuildContinuousTicks(NTRenderContext context, double min, double max, float plotWidth, bool usesIntegralTicks) {
        if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max)) {
            return;
        }

        if (Chart.IsXAxisDateTime) {
            BuildDateTimeTicks(context, min, max, plotWidth);
            return;
        }

        if (usesIntegralTicks) {
            BuildIntegralTicks(context, min, max, plotWidth);
            return;
        }

        if (Math.Abs(max - min) < double.Epsilon) {
            _cachedTicks.Add(new AxisTick(min, FormatLabel(ToLabelValue(min), false)));
            _textFont.MeasureText(_cachedTicks[0].Label, out var bounds);
            ApplyLabelRotationIfNeeded(context, plotWidth);
            return;
        }

        var minLabel = FormatLabel(ToLabelValue(min), false);
        var maxLabel = FormatLabel(ToLabelValue(max), false);

        _textFont.MeasureText(minLabel, out var minBounds);
        _textFont.MeasureText(maxLabel, out var maxBounds);
        var estWidth = Math.Max(minBounds.Width, maxBounds.Width);

        var targetTicks = EstimateTargetTicks(plotWidth, estWidth, context.Density, preferDensity: Chart.IsXAxisDateTime);
        var spacing = CalculateNiceSpacing(min, max, targetTicks);

        if (spacing <= 0 || double.IsInfinity(spacing) || double.IsNaN(spacing)) {
            _cachedTicks.Add(new AxisTick(min, minLabel));
            _cachedTicks.Add(new AxisTick(max, maxLabel));
            ApplyLabelRotationIfNeeded(context, plotWidth);
            return;
        }

        // A label format coarser than the spacing (N0 across 0 to 1) repeats labels, so widen the spacing until they differ.
        while (!TryAddLinearTicks(min, max, spacing) && spacing < Math.Abs(max - min)) {
            spacing = NextNiceSpacing(spacing);
        }

        if (_cachedTicks.Count == 0) {
            _cachedTicks.Add(new AxisTick(min, minLabel));
            _cachedTicks.Add(new AxisTick(max, maxLabel));
        }

        ApplyLabelRotationIfNeeded(context, plotWidth);
    }

    private void BuildIntegralTicks(NTRenderContext context, double min, double max, float plotWidth) {
        if (max < min) {
            (min, max) = (max, min);
        }

        if (Math.Abs(max - min) < double.Epsilon) {
            _cachedTicks.Add(new AxisTick(Math.Round(min), FormatLabel(ToLabelValue(Math.Round(min)), false)));
            ApplyLabelRotationIfNeeded(context, plotWidth);
            return;
        }

        var integralMin = Math.Floor(min);
        var integralMax = Math.Ceiling(max);

        var minLabel = FormatLabel(ToLabelValue(integralMin), false);
        var maxLabel = FormatLabel(ToLabelValue(integralMax), false);
        _textFont.MeasureText(minLabel, out var minBounds);
        _textFont.MeasureText(maxLabel, out var maxBounds);
        var estWidth = Math.Max(minBounds.Width, maxBounds.Width);

        var targetTicks = EstimateTargetTicks(plotWidth, estWidth, context.Density);
        var spacing = Math.Max(1d, Math.Ceiling(CalculateNiceSpacing(integralMin, integralMax, targetTicks)));
        var firstTick = Math.Ceiling(integralMin / spacing) * spacing;
        var epsilon = Math.Max(1d, spacing / 10000d);

        for (var tick = firstTick; tick <= integralMax + epsilon; tick += spacing) {
            if (tick < integralMin - epsilon) {
                continue;
            }

            AddDistinctTick(tick);
        }

        if (_cachedTicks.Count == 0) {
            AddDistinctTick(integralMin);
            if (integralMax != integralMin) {
                AddDistinctTick(integralMax);
            }
        }

        EnsureZeroTick(min, max);
        ApplyLabelRotationIfNeeded(context, plotWidth);

        void AddDistinctTick(double tickValue) {
            var label = FormatLabel(ToLabelValue(tickValue), false);
            if (_cachedTicks.Count > 0 && _cachedTicks[^1].Label == label) {
                return;
            }

            _cachedTicks.Add(new AxisTick(tickValue, label));
        }
    }

    private void BuildDateTimeTicks(NTRenderContext context, double min, double max, float plotWidth) {
        if (Math.Abs(max - min) < double.Epsilon) {
            _cachedTicks.Add(new AxisTick(min, FormatLabel(ToLabelValue(min), false)));
            _activeDateGroupingLevel = NTDateGroupingLevel.Day;
            UpdateTickLabelHeight(context);
            return;
        }

        _activeDateGroupingLevel = ResolveDateGroupingLevel(min, max, plotWidth, context.Density);

        var startTicks = (long)Math.Round(Math.Min(min, max));
        var endTicks = (long)Math.Round(Math.Max(min, max));
        startTicks = Math.Clamp(startTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        endTicks = Math.Clamp(endTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);

        var groupedTicks = GetOrCreateGroupedDateTicks(startTicks, endTicks, _activeDateGroupingLevel);
        foreach (var tick in DownsampleTicksForReadability(groupedTicks, plotWidth, context.Density)) {
            _cachedTicks.Add(tick);
        }

        if (_cachedTicks.Count == 0) {
            var start = new DateTime(startTicks);
            var end = new DateTime(endTicks);
            _cachedTicks.Add(new AxisTick(startTicks, FormatLabel(start, false)));
            if (endTicks != startTicks) {
                _cachedTicks.Add(new AxisTick(endTicks, FormatLabel(end, false)));
            }
        }

        ApplyLabelRotationIfNeeded(context, plotWidth);
    }

    private void ApplyLabelRotationIfNeeded(NTRenderContext context, float plotWidth) {
        if (_cachedTicks.Count <= 1) {
            if (_tickLabelHeight <= 0f) {
                UpdateTickLabelHeight(context);
            }
            return;
        }

        const int maxSamples = 24;
        var step = Math.Max(1, _cachedTicks.Count / maxSamples);
        float maxLabelWidth = 0f;

        for (var i = 0; i < _cachedTicks.Count; i += step) {
            _textFont.MeasureText(_cachedTicks[i].Label, out var bounds);
            maxLabelWidth = Math.Max(maxLabelWidth, bounds.Width);
        }

        if ((_cachedTicks.Count - 1) % step != 0) {
            _textFont.MeasureText(_cachedTicks[^1].Label, out var bounds);
            maxLabelWidth = Math.Max(maxLabelWidth, bounds.Width);
        }

        var labelSlotWidth = plotWidth / Math.Max(1, _cachedTicks.Count - 1);
        if (maxLabelWidth + (5f * context.Density) > labelSlotWidth) {
            _rotation = RotatedLabelDegrees;
            FitTickLabels(null, context.Density);
        }
        else {
            _rotation = 0f;
        }

        UpdateTickLabelHeight(context);
    }

    private (float MaxWidth, float MaxHeight) MeasureSampleLabels(NTRenderContext context, int start, int end, Func<int, string> labelFactory) {
        const int maxSamples = 24;
        var count = end - start + 1;
        if (count <= 0) {
            return (0, 0);
        }

        var step = Math.Max(1, count / maxSamples);
        float maxWidth = 0;
        float maxHeight = 0;

        for (var i = start; i <= end; i += step) {
            var label = labelFactory(i);
            _textFont.MeasureText(label, out var bounds);
            maxWidth = Math.Max(maxWidth, bounds.Width);
            maxHeight = Math.Max(maxHeight, bounds.Height);
        }

        if ((end - start) % step != 0) {
            var label = labelFactory(end);
            _textFont.MeasureText(label, out var bounds);
            maxWidth = Math.Max(maxWidth, bounds.Width);
            maxHeight = Math.Max(maxHeight, bounds.Height);
        }

        return (maxWidth, maxHeight);
    }

    private static int EstimateTargetTicks(float plotWidth, float estimatedLabelWidth, float density, bool preferDensity = false) {
        var padding = preferDensity ? (4 * density) : (8 * density);
        var width = Math.Max(1f, estimatedLabelWidth + padding);
        var densityBoost = preferDensity ? 1.25f : 1.45f;
        var minTicks = preferDensity ? 8 : 4;
        return Math.Max(minTicks, (int)((plotWidth / width) * densityBoost));
    }

    private bool UsesIntegralTicks() {
        var type = Nullable.GetUnderlyingType(typeof(TAxisType)) ?? typeof(TAxisType);
        if (IsIntegralNumericType(type)) {
            return true;
        }

        if (!RequestsIntegralLabels()) {
            return false;
        }

        return VisibleAxisValuesAreIntegral();
    }

    private bool VisibleAxisValuesAreIntegral() {
        if (Chart is not NTChart<TData> ntChart) {
            return false;
        }

        var hasValues = false;
        foreach (var series in ntChart.Series.OfType<NTCartesianSeries<TData>>().Where(s => s.IsEffectivelyVisible)) {
            foreach (var item in series.Data) {
                if (!TryConvertToDouble(ValueSelector(item), out var value)) {
                    return false;
                }

                hasValues = true;
                if (!IsWholeNumber(value)) {
                    return false;
                }
            }
        }

        return hasValues;
    }

    private bool RequestsIntegralLabels() {
        if (string.IsNullOrWhiteSpace(LabelFormat)) {
            return false;
        }

        return !LabelFormat.Contains('.', StringComparison.Ordinal);
    }

    private static bool TryConvertToDouble(object? value, out double result) {
        if (value is null) {
            result = 0;
            return false;
        }

        if (value is IConvertible convertible) {
            try {
                result = convertible.ToDouble(null);
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch {
                result = 0;
                return false;
            }
        }

        result = 0;
        return false;
    }

    private static bool IsIntegralNumericType(Type type) {
        return type == typeof(byte) ||
               type == typeof(sbyte) ||
               type == typeof(short) ||
               type == typeof(ushort) ||
               type == typeof(int) ||
               type == typeof(uint) ||
               type == typeof(long) ||
               type == typeof(ulong);
    }

    private static bool IsWholeNumber(double value) => Math.Abs(value - Math.Round(value)) < 1e-9;

    private void EnsureZeroTick(double min, double max) {
        if (min > 0d || max < 0d || _cachedTicks.Any(t => Math.Abs(t.Value) < 1e-9)) {
            return;
        }

        var zeroTick = new AxisTick(0d, FormatLabel(ToLabelValue(0d), false));
        var insertIndex = _cachedTicks.FindIndex(t => t.Value > 0d);
        if (insertIndex < 0) {
            _cachedTicks.Add(zeroTick);
        }
        else {
            _cachedTicks.Insert(insertIndex, zeroTick);
        }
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

    // Fills the ticks at multiples of spacing; returns false as soon as two neighbors share a label.
    private bool TryAddLinearTicks(double min, double max, double spacing) {
        _cachedTicks.Clear();

        // Each tick is index * spacing rounded to the spacing's digits, so float error never reaches the label (0.15000000000000002).
        var digits = Math.Clamp(-(int)Math.Floor(Math.Log10(spacing)), 0, 15);
        for (var i = Math.Ceiling(min / spacing); i * spacing <= max + (spacing / 10000.0); i++) {
            var tick = Math.Round(i * spacing, digits);
            var label = FormatLabel(ToLabelValue(tick), false);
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

    private object ToLabelValue(double scaledValue) {
        if (!Chart.IsXAxisDateTime) {
            return scaledValue;
        }

        var ticks = (long)Math.Round(scaledValue);
        if (ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks) {
            return new DateTime(ticks);
        }

        return scaledValue;
    }

    private float GetTitleHeight(NTRenderContext context, SKFont font) {
        if (string.IsNullOrEmpty(Title)) {
            return 0f;
        }

        font.MeasureText(Title, out var bounds);
        return bounds.Height + (5 * context.Density);
    }

    private void UpdateTickLabelHeight(NTRenderContext context) {
        if (_cachedTicks.Count == 0) {
            _tickLabelHeight = 0f;
            return;
        }

        var maxLabelHeight = 0f;
        for (var i = 0; i < _cachedTicks.Count; i++) {
            var layout = GetTickLabelLayout(_cachedTicks[i]);
            maxLabelHeight = Math.Max(maxLabelHeight, layout.Bounds.Height);
        }

        _tickLabelHeight = maxLabelHeight;
    }

    private TickLabelLayout GetTickLabelLayout(AxisTick tick) {
        var lines = tick.Lines ?? [tick.Label];
        if (_rotation != 0f) {
            _textFont.MeasureText(lines[0], out var rotatedBounds);
            var rightAlignedBounds = OffsetBounds(rotatedBounds, -rotatedBounds.Right);
            return new TickLabelLayout(lines, RotateBounds(rightAlignedBounds, RotatedLabelDegrees), rightAlignedBounds, SKTextAlign.Right, RotatedLabelDegrees);
        }

        // Each line is centered on the tick and sits one line spacing below the previous one.
        var bounds = SKRect.Empty;
        for (var i = 0; i < lines.Length; i++) {
            _textFont.MeasureText(lines[i], out var lineBounds);
            lineBounds = OffsetBounds(lineBounds, -(lineBounds.Left + lineBounds.Right) / 2f);
            lineBounds.Offset(0, i * _textFont.Spacing);
            bounds = i == 0 ? lineBounds : SKRect.Union(bounds, lineBounds);
        }
        return new TickLabelLayout(lines, bounds, bounds, SKTextAlign.Center, 0f);
    }

    private static SKRect OffsetBounds(SKRect bounds, float deltaX) => new(bounds.Left + deltaX, bounds.Top, bounds.Right + deltaX, bounds.Bottom);

    private static SKRect RotateBounds(SKRect bounds, float degrees) {
        var radians = degrees * (MathF.PI / 180f);
        var cos = MathF.Cos(radians);
        var sin = MathF.Sin(radians);

        var corners = new[] {
            new SKPoint(bounds.Left, bounds.Top),
            new SKPoint(bounds.Right, bounds.Top),
            new SKPoint(bounds.Right, bounds.Bottom),
            new SKPoint(bounds.Left, bounds.Bottom)
        };

        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;

        foreach (var corner in corners) {
            var rotatedX = (corner.X * cos) - (corner.Y * sin);
            var rotatedY = (corner.X * sin) + (corner.Y * cos);
            minX = Math.Min(minX, rotatedX);
            minY = Math.Min(minY, rotatedY);
            maxX = Math.Max(maxX, rotatedX);
            maxY = Math.Max(maxY, rotatedY);
        }

        return new SKRect(minX, minY, maxX, maxY);
    }

    private static float ClampLabelAnchorX(float desiredX, SKRect labelBounds, SKRect totalArea, float density) {
        var horizontalPadding = 2f * density;
        var minX = totalArea.Left + horizontalPadding - labelBounds.Left;
        var maxX = totalArea.Right - horizontalPadding - labelBounds.Right;
        if (minX > maxX) {
            return desiredX;
        }

        return Math.Clamp(desiredX, minX, maxX);
    }

    private float GetTitleReservedHeight(float density) => string.IsNullOrEmpty(Title)
        ? 0f
        : _titleHeight.GetValueOrDefault() + (4f * density);

    /// <inheritdoc />
    public string FormatValue(object? value, bool forTooltip = false) => FormatLabel(value, forTooltip);

    /// <inheritdoc />
    public NTDateGroupingLevel ResolveDateGroupingLevel(double min, double max, float plotWidth, float density) {
        if (!Chart.IsXAxisDateTime || !EnableAutoDateGrouping) {
            return NTDateGroupingLevel.None;
        }

        var startTicks = (long)Math.Round(Math.Min(min, max));
        var endTicks = (long)Math.Round(Math.Max(min, max));
        startTicks = Math.Clamp(startTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        endTicks = Math.Clamp(endTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);

        var pointCapacity = Math.Max(8, (int)Math.Floor(plotWidth / Math.Max(2f, 4f * density)));
        var dayThreshold = DateGroupingThreshold > 0 ? Math.Max(DateGroupingThreshold, pointCapacity) : pointCapacity;
        var (visibleDays, _, visibleYears) = CountVisibleDateDensity(startTicks, endTicks);

        // Strict LOD order: Year -> Month -> Day(show all).
        if (visibleDays <= dayThreshold) {
            return NTDateGroupingLevel.Day;
        }

        if (visibleYears > 5) {
            return NTDateGroupingLevel.Year;
        }

        return NTDateGroupingLevel.Month;
    }

    private string FormatLabel(object? value, bool forTooltip) {
        if (value is null) {
            return string.Empty;
        }

        if (LabelFormatter is { } formatter && TryGetAxisValue(value, out var axisValue)) {
            return formatter(axisValue);
        }

        if (!string.IsNullOrEmpty(LabelFormat)) {
            try {
                return string.Format(LabelFormat, value);
            }
            catch {
                return value.ToString() ?? string.Empty;
            }
        }

        if (value is DateTime dt) {
            var level = _activeDateGroupingLevel == NTDateGroupingLevel.None
                ? ResolveDateGroupingLevelFromCurrentView()
                : _activeDateGroupingLevel;

            return level switch {
                NTDateGroupingLevel.Year => dt.ToString("yyyy"),
                NTDateGroupingLevel.Month => dt.ToString("MMM yyyy"),
                NTDateGroupingLevel.Day => dt.ToString("MM/dd/yyyy"),
                _ => forTooltip ? dt.ToString("MM/dd/yyyy") : dt.ToString("d")
            };
        }

        return value.ToString() ?? string.Empty;
    }

    // Categories and dates reach the formatter as they are; numeric ticks are doubles converted to the axis's numeric type.
    private static bool TryGetAxisValue(object value, out TAxisType axisValue) {
        if (value is TAxisType typed) {
            axisValue = typed;
            return true;
        }

        var target = Nullable.GetUnderlyingType(typeof(TAxisType)) ?? typeof(TAxisType);
        if (value is double number && !target.IsEnum && Type.GetTypeCode(target) is >= TypeCode.SByte and <= TypeCode.Decimal) {
            axisValue = (TAxisType)Convert.ChangeType(number, target, CultureInfo.InvariantCulture);
            return true;
        }

        axisValue = default!;
        return false;
    }

    private NTDateGroupingLevel ResolveDateGroupingLevelFromCurrentView() {
        if (!Chart.IsXAxisDateTime || !EnableAutoDateGrouping) {
            return NTDateGroupingLevel.None;
        }

        var (min, max) = Chart.GetXRange(this, true);
        var plotWidth = Chart is NTChart<TData> ntChart ? ntChart.LastPlotArea.Width : 0f;
        return ResolveDateGroupingLevel(min, max, Math.Max(1f, plotWidth), Math.Max(0.1f, Chart.Density));
    }

    private (int VisibleDays, int VisibleMonths, int VisibleYears) CountVisibleDateDensity(long minTicks, long maxTicks) {
        if (maxTicks < minTicks) {
            (minTicks, maxTicks) = (maxTicks, minTicks);
        }

        minTicks = Math.Clamp(minTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        maxTicks = Math.Clamp(maxTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);

        var start = new DateTime(minTicks).Date;
        var end = new DateTime(maxTicks).Date;
        if (end < start) {
            return (0, 0, 0);
        }

        var visibleDaysLong = (end - start).Days + 1L;
        var visibleMonthsLong = ((end.Year - start.Year) * 12L) + end.Month - start.Month + 1L;
        var visibleYearsLong = (end.Year - start.Year) + 1L;

        return (
            (int)Math.Clamp(visibleDaysLong, 0L, int.MaxValue),
            (int)Math.Clamp(visibleMonthsLong, 0L, int.MaxValue),
            (int)Math.Clamp(visibleYearsLong, 0L, int.MaxValue));
    }

    private IReadOnlyList<AxisTick> GetOrCreateGroupedDateTicks(long minTicks, long maxTicks, NTDateGroupingLevel level) {
        if (level == NTDateGroupingLevel.None) {
            return [];
        }

        if (maxTicks < minTicks) {
            (minTicks, maxTicks) = (maxTicks, minTicks);
        }
        minTicks = Math.Clamp(minTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        maxTicks = Math.Clamp(maxTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);

        var key = new DateTickCacheKey(level, minTicks, maxTicks);
        if (_groupedDateTickCache.TryGetValue(key, out var cached)) {
            return cached;
        }

        var ticksSorted = BuildGroupedDateTicks(minTicks, maxTicks, level);

        if (_groupedDateTickCache.Count > 32) {
            _groupedDateTickCache.Clear();
        }
        _groupedDateTickCache[key] = ticksSorted;
        return ticksSorted;
    }

    private List<AxisTick> BuildGroupedDateTicks(long minTicks, long maxTicks, NTDateGroupingLevel level) {
        var start = new DateTime(minTicks);
        var end = new DateTime(maxTicks);
        if (end < start) {
            return [];
        }

        var ticks = new List<AxisTick>();

        if (level == NTDateGroupingLevel.Year) {
            for (var year = start.Year; year <= end.Year; year++) {
                var dt = new DateTime(year, 7, 1);
                ticks.Add(new AxisTick(dt.Ticks, FormatLabel(dt, false)));
            }
            return ticks;
        }

        if (level == NTDateGroupingLevel.Month) {
            var cursor = new DateTime(start.Year, start.Month, 1);
            var endMonth = new DateTime(end.Year, end.Month, 1);
            while (cursor <= endMonth) {
                var dt = cursor.AddDays(14);
                ticks.Add(new AxisTick(dt.Ticks, FormatLabel(dt, false)));
                cursor = cursor.AddMonths(1);
            }
            return ticks;
        }

        var dayCursor = start.Date;
        var dayEnd = end.Date;
        while (dayCursor <= dayEnd) {
            ticks.Add(new AxisTick(dayCursor.Ticks, FormatLabel(dayCursor, false)));
            dayCursor = dayCursor.AddDays(1);
        }

        return ticks;
    }

    private IReadOnlyList<AxisTick> DownsampleTicksForReadability(IReadOnlyList<AxisTick> ticks, float plotWidth, float density) {
        if (ticks.Count <= 2 || plotWidth <= 0) {
            return ticks;
        }

        var sampleStep = Math.Max(1, ticks.Count / 24);
        float maxWidth = 0f;
        for (var i = 0; i < ticks.Count; i += sampleStep) {
            _textFont.MeasureText(ticks[i].Label, out var bounds);
            maxWidth = Math.Max(maxWidth, bounds.Width);
        }

        var minSpacing = Math.Max(24f * density, maxWidth + (10f * density));
        var maxReadableTicks = Math.Max(2, (int)Math.Floor(plotWidth / minSpacing));
        if (ticks.Count <= maxReadableTicks) {
            return ticks;
        }

        var step = Math.Max(1, (int)Math.Ceiling((ticks.Count - 1d) / (maxReadableTicks - 1d)));
        var reduced = new List<AxisTick>(maxReadableTicks + 1);
        for (var i = 0; i < ticks.Count; i += step) {
            reduced.Add(ticks[i]);
        }

        if (reduced.Count == 0 || reduced[^1].Value != ticks[^1].Value) {
            reduced.Add(ticks[^1]);
        }

        return reduced;
    }

    private static long GetDateBucketKey(DateTime dt, NTDateGroupingLevel level) {
        return level switch {
            NTDateGroupingLevel.Year => new DateTime(dt.Year, 7, 1).Ticks,
            NTDateGroupingLevel.Month => new DateTime(dt.Year, dt.Month, 1).AddDays(14).Ticks,
            _ => dt.Date.Ticks
        };
    }

    [MemberNotNull(nameof(_textPaint), nameof(_textFont), nameof(_titlePaint), nameof(_titleFont), nameof(_linePaint))]
    private void InitializePaints(NTRenderContext context) {
        _textPaint ??= new SKPaint {
            IsAntialias = true
        };
        _textPaint.Color = NTChartTokens.SecondaryTextColor(Chart);
        _textFont ??= new SKFont(NTChartTokens.Typeface(NTTypography.BodySmall), AxisFontSize * context.Density);
        _textFont.Size = AxisFontSize * context.Density;

        _titlePaint ??= new SKPaint {
            IsAntialias = true,
            Color = context.TextColor
        };
        _titlePaint.Color = context.TextColor;
        _titleFont ??= new SKFont(NTChartTokens.Typeface(NTTypography.TitleSmall), TitleFontSize * context.Density);
        _titleFont.Size = TitleFontSize * context.Density;

        _linePaint ??= new SKPaint {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1 * context.Density
        };
        _linePaint.Color = Chart.GetThemeColor(NTColor.Outline);
        _linePaint.StrokeWidth = context.Density;
    }

    // Lines holds the drawn text once it was wrapped or shortened; Truncated marks text cut off by an ellipsis.
    private readonly record struct AxisTick(double Value, string Label, string[]? Lines = null, bool Truncated = false);

    // Bounds is relative to the text anchor after rotation; LocalBounds is the same box before rotation.
    private readonly record struct TickLabelLayout(string[] Lines, SKRect Bounds, SKRect LocalBounds, SKTextAlign TextAlign, float RotationDegrees);

    private readonly record struct AxisCacheKey(
        bool IsCategorical,
        List<object>? Categories,
        double Min,
        double Max,
        double PlotWidth,
        double Density,
        float AxisFontSize,
        string? LabelFormat,
        string? Title,
        float TitleFontSize,
        bool UsesIntegralTicks,
        bool EnableAutoDateGrouping,
        int DateGroupingThreshold,
        float? MaxLabelWidth,
        Func<TAxisType, string>? LabelFormatter);

    private readonly record struct DateTickCacheKey(
        NTDateGroupingLevel Level,
        long MinTicks,
        long MaxTicks);
}
