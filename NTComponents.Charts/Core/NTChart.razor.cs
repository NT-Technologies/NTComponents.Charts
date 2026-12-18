using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using NTComponents.Charts;
using NTComponents.Charts.Core.Axes;
using NTComponents.Charts.Core.Series;
using NTComponents.Core;
using NTComponents.Ext;
using SkiaSharp;
using SkiaSharp.Views.Blazor;

namespace NTComponents.Charts.Core;

/// <summary>
///     The base class for all charts in the NTComponents.Charts library.
/// </summary>
[CascadingTypeParameter(nameof(TData))]
public partial class NTChart<TData> : NTDisposableComponentBase, IChart<TData> where TData : class {

    internal void RegisterLegend(NTLegend<TData> legend) {
        if (Legend is not null) {
            throw new InvalidOperationException("Only one legend can be registered to the chart.");
        }
        Legend = legend;
    }

    internal void UnregisterLegend(NTLegend<TData> legend) {
        if (ReferenceEquals(Legend, legend)) {
            Legend = null;
        }
    }

    /// <inheritdoc />
    protected override void OnParametersSet() {
        base.OnParametersSet();
        if (TitleOptions is null) {
            _title?.Dispose();
            _title = null;
            _lastTitleOptionsRef = null;
        }
        else {
            // Keep a single title renderable instance while title options are enabled.
            _title ??= new(this);
            if (!ReferenceEquals(_lastTitleOptionsRef, TitleOptions)) {
                _title.Invalidate();
                _lastTitleOptionsRef = TitleOptions;
            }
        }
        InvalidateAppearance();
        RequestDraw(geometryChanged: true);
    }

    /// <summary>
    ///     Gets the X axis registered with this chart.
    /// </summary>
    public INTXAxis<TData> XAxis { get; private set; }

    /// <summary>
    ///     Registers an X axis with the chart. Only one X axis may be registered at a time.
    /// </summary>
    /// <param name="axis">The X axis to register.</param>
    public void RegisterAxis(INTXAxis<TData> axis) {
        ArgumentNullException.ThrowIfNull(axis, nameof(axis));
        if (!ReferenceEquals(XAxis, _defaultXAxis)) {
            throw new InvalidOperationException("Only one X axis can be registered to the chart.");
        }

        XAxis = axis;
    }

    /// <summary>
    ///     Unregisters the given X axis from the chart, restoring the default X axis.
    /// </summary>
    /// <param name="axis">The X axis to unregister.</param>
    public void UnregisterAxis(INTXAxis<TData> axis) {
        if (ReferenceEquals(XAxis, axis)) {
            XAxis = _defaultXAxis;
        }
    }
    private readonly INTYAxis<TData> _defaultYAxis;
    private readonly INTXAxis<TData> _defaultXAxis;

    /// <summary>
    ///     Gets the primary Y axis registered with this chart.
    /// </summary>
    public INTYAxis<TData> YAxis { get; private set; }

    /// <summary>
    ///     Gets the secondary Y axis registered with this chart, if any.
    /// </summary>
    public INTYAxis<TData>? SecondaryYAxis { get; private set; }

    /// <summary>
    ///     Initializes a new instance of <see cref="NTChart{TData}" /> with default X and Y axes.
    /// </summary>
    public NTChart() {
        _defaultYAxis = new NTYAxisOptions<TData, decimal>(_ => 0m);
        _defaultXAxis = new NTXAxisOptions<TData, object>(_ => default!);

        XAxis = _defaultXAxis;
        YAxis = _defaultYAxis;
        AttachDefaultAxes();
    }

    /// <summary>
    ///     Registers a Y axis with the chart. A primary and optional secondary Y axis are supported.
    /// </summary>
    /// <param name="axis">The Y axis to register.</param>
    public void RegisterAxis(INTYAxis<TData> axis) {
        ArgumentNullException.ThrowIfNull(axis, nameof(axis));
        if (ReferenceEquals(YAxis, _defaultYAxis)) {
            YAxis = axis;
        }
        else if (SecondaryYAxis is null) {
            SecondaryYAxis = axis;
        }
        else {
            throw new InvalidOperationException("Only two Y axes can be registered to the chart.");
        }
    }

    /// <summary>
    ///     Unregisters the given Y axis from the chart, promoting the secondary axis to primary if needed.
    /// </summary>
    /// <param name="axis">The Y axis to unregister.</param>
    public void UnregisterAxis(INTYAxis<TData> axis) {
        if (ReferenceEquals(YAxis, axis)) {
            if (SecondaryYAxis is not null) {
                YAxis = SecondaryYAxis;
                SecondaryYAxis = null;
            }
            else {
                YAxis = _defaultYAxis;
            }
        }
        else if (ReferenceEquals(SecondaryYAxis, axis)) {
            SecondaryYAxis = null;
        }
    }

    private NTTitle<TData>? _title;
    private NTTitleOptions? _lastTitleOptionsRef;
    private static readonly RenderOrdered[] RenderOrders = Enum.GetValues<RenderOrdered>();
    private readonly Dictionary<RenderOrdered, List<IRenderable>> _renderablesByOrder = RenderOrders.ToDictionary(r => r, _ => new List<IRenderable>());
    // Scratch lists reused by every frame and pointer event so neither allocates.
    private readonly List<NTBaseSeries<TData>> _renderSeries = [];
    private readonly List<NTBaseSeries<TData>> _interactionSeries = [];
    private bool _defaultAxesAttached;

    private void AttachDefaultAxes() {
        if (_defaultAxesAttached) {
            return;
        }

        if (_defaultXAxis is NTAxisOptions<TData> xAxis) {
            xAxis.AttachChart(this);
        }

        if (_defaultYAxis is NTAxisOptions<TData> yAxis) {
            yAxis.AttachChart(this);
        }

        _defaultAxesAttached = true;
    }
    /// <summary>
    ///     Registers a renderable object so it participates in the chart's render pipeline.
    /// </summary>
    /// <param name="renderable">The renderable to register.</param>
    public void RegisterRenderable(IRenderable renderable) {
        ArgumentNullException.ThrowIfNull(renderable, nameof(renderable));
        var list =
        _renderablesByOrder[renderable.RenderOrder];
        if (!list.Contains(renderable)) {
            list.Add(renderable);
            RequestDraw(geometryChanged: true);
        }
    }
    /// <summary>
    ///     Unregisters a renderable object from the chart's render pipeline.
    /// </summary>
    /// <param name="renderable">The renderable to unregister.</param>
    public void UnregisterRenderable(IRenderable renderable) {
        _renderablesByOrder[renderable.RenderOrder].Remove(renderable);
        RequestDraw(geometryChanged: true);
    }

    /// <summary>
    ///     Invalidates all registered renderables, forcing a full redraw on the next paint cycle.
    /// </summary>
    public void Invalidate() {
        foreach (var renderable in _renderablesByOrder.SelectMany(kvp => kvp.Value)) {
            renderable.Invalidate();
        }
        InvalidateDataCaches();
        RequestDraw(geometryChanged: true);
    }

    /// <summary>
    ///     Gets or sets whether to allow exporting the chart as a PNG.
    /// </summary>
    [Parameter]
    public bool AllowExport { get; set; } = true;

    /// <summary>
    ///     Gets or sets the background color of the chart canvas.
    /// </summary>
    [Parameter]
    public NTColor BackgroundColor { get; set; } = NTColor.Surface;

    /// <summary>
    ///     Optional chart annotations rendered over the plot area.
    /// </summary>
    [Parameter]
    public IReadOnlyList<NTChartAnnotation> Annotations { get; set; } = Array.Empty<NTChartAnnotation>();

    /// <summary>
    ///     Gets or sets whether to show debug information, such as render time per frame.
    /// </summary>
    [Parameter]
    public bool DebugView { get; set; }

    /// <summary>
    ///     Gets or sets the child content.
    /// </summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    /// <inheritdoc />
    public override string? ElementClass => CssClassBuilder.Create("nt-chart")
        .AddFromAdditionalAttributes(AdditionalAttributes)
        .Build();

    /// <inheritdoc />
    public override string? ElementStyle => CssStyleBuilder.Create()
        .AddFromAdditionalAttributes(AdditionalAttributes)
        .Build();

    /// <summary>
    ///     Gets or sets whether to use GPU-accelerated (WebGL) rendering when available.
    /// </summary>
    [Parameter]
    public bool EnableHardwareAcceleration { get; set; } = true;

    /// <summary>
    ///     Gets or sets the NTComponents motion duration for hover animations.
    /// </summary>
    [Parameter]
    public NTMotionDuration HoverAnimationDuration { get; set; } = NTChartTokens.HoverDuration;

    /// <summary>
    ///     Gets or sets the NTComponents easing curve for hover animations.
    /// </summary>
    [Parameter]
    public NTMotionEasing HoverAnimationEasing { get; set; } = NTMotionEasing.Standard;

    /// <summary>
    ///     Gets or sets the margin around the chart.
    /// </summary>
    [Parameter]
    public ChartMargin Margin { get; set; } = ChartMargin.All(NTChartTokens.ChartMargin);

    /// <summary>
    ///     Gets or sets the default color palette for the chart.
    /// </summary>
    [Parameter]
    public List<(NTColor Background, NTColor Text)> Palette { get; set; } =
    [
        (NTColor.Primary, NTColor.OnPrimary),
        (NTColor.Tertiary, NTColor.OnTertiary),
        (NTColor.Secondary, NTColor.OnSecondary),
        (NTColor.Assert, NTColor.OnAssert),
        (NTColor.Warning, NTColor.OnWarning),
        (NTColor.Success, NTColor.OnSuccess)
    ];

    /// <summary>
    ///     Gets or sets the padding percentage for the axis ranges (0 to 1).
    /// </summary>
    [Parameter]
    public double RangePadding { get; set; } = 0.05;

    /// <summary>
    ///     Gets or sets the default text color for the chart (titles, labels).
    /// </summary>
    [Parameter]
    public NTColor TextColor { get; set; } = NTColor.OnSurface;

    /// <summary>
    ///     Gets or sets the background color of the tooltip.
    /// </summary>
    [Parameter]
    public NTColor TooltipBackgroundColor { get; set; } = NTColor.SurfaceContainer;

    /// <summary>
    ///     Gets or sets the text color of the tooltip.
    /// </summary>
    [Parameter]
    public NTColor TooltipTextColor { get; set; } = NTColor.OnSurfaceVariant;

    /// <summary>
    ///     Gets the bold default font used for chart titles and labels.
    /// </summary>
    public SKFont DefaultFont => _defaultFont ??= new SKFont(NTRobotoFonts.Bold, 12);
    /// <summary>
    ///     Gets the data point currently under the mouse cursor, or <see langword="null" /> if none.
    /// </summary>
    public TData? HoveredDataPoint { get; private set; }
    internal LegendItemInfo<TData>? HoveredLegendItem { get; private set; }

    /// <summary>
    ///     Gets the zero-based index of the data point currently hovered, or <see langword="null" /> if none.
    /// </summary>
    public int? HoveredPointIndex { get; private set; }

    /// <summary>
    ///     Gets the series that contains the currently hovered data point, or <see langword="null" /> if none.
    /// </summary>
    public NTBaseSeries<TData>? HoveredSeries { get; private set; }

    // Cached with the other data caches: series ask for it in every range calculation, and it boxes one X value per series.
    /// <summary>
    ///     Gets a value indicating whether the X axis of any series uses <see cref="DateTime" /> values.
    /// </summary>
    public bool IsXAxisDateTime => _cachedIsXAxisDateTime ??= Series.Any(s => s.Data?.FirstOrDefault() is { } first && s.XValue(first) is DateTime);

    internal bool IsXPanEnabled => Series.Any(s => s.Interactions.HasFlag(ChartInteractions.XPan));
    internal bool IsXZoomEnabled => Series.Any(s => s.Interactions.HasFlag(ChartInteractions.XZoom));
    internal bool IsYPanEnabled => Series.Any(s => s.Interactions.HasFlag(ChartInteractions.YPan));
    internal bool IsYZoomEnabled => Series.Any(s => s.Interactions.HasFlag(ChartInteractions.YZoom));
    /// <summary>
    ///     Gets the <see cref="NTLegend{TData}" /> registered with this chart, or <see langword="null" /> if none.
    /// </summary>
    public NTLegend<TData>? Legend { get; private set; }

    /// <summary>
    ///     Gets the medium-weight regular font used for axis labels and other secondary text.
    /// </summary>
    public SKFont RegularFont => _regularFont ??= new SKFont(NTRobotoFonts.Medium, 12);
    /// <summary>
    ///     Gets the list of all series added to this chart.
    /// </summary>
    public List<NTBaseSeries<TData>> Series { get; } = [];

    /// <summary>
    ///     Gets the CSS cursor style for the chart canvas based on current interaction state.
    /// </summary>
    protected string CanvasStyle {
        get {
            if (_isDraggingLegend) {
                return "cursor: move;";
            }

            if (_isHoveringLegend) {
                return "cursor: pointer;";
            }

            if (HoveredSeries is not null && IsHoveredSeriesClickable(HoveredSeries)) {
                return "cursor: pointer;";
            }

            return IsAnySeriesPanning() ? "cursor: grabbing;" : (IsXPanEnabled || IsYPanEnabled) ? "cursor: grab;" : "cursor: default;";
        }
    }

    // Hover alone is not an affordance: only series that react to a click show the pointer cursor.
    private bool IsHoveredSeriesClickable(NTBaseSeries<TData> series) => series.OnClick.HasDelegate
        || series is NTTreeMapSeries<TData> or NTBubblePackSeries<TData>
        || (series is NTLineSeries<TData> line && (line.ZoomToDateGroupOnClick || line.OnDateGroupClick.HasDelegate) && IsXAxisDateTime);

    /// <summary>
    ///     Gets the JavaScript runtime used for JS interop operations.
    /// </summary>
    [Inject]
    protected IJSRuntime JSRuntime { get; set; } = default!;

    /// <summary>
    ///     Gets the last recorded mouse position in device pixels, or <see langword="null" /> if the mouse is outside the chart.
    /// </summary>
    public SKPoint? LastMousePosition { get; private set; }
    internal SKRect LastPlotArea { get; private set; }
    private SKFont? _defaultFont;
    private SKFont? _regularFont;
    private readonly Dictionary<NTColor, SKColor> _resolvedColors = [];
    private readonly Dictionary<NTBaseSeries<TData>, SKRect> _treeMapAreas = [];
    private List<object>? _cachedAllX;
    private List<object>? _cachedAllY;
    private Dictionary<object, int>? _cachedXIndexMap;
    private bool? _cachedIsXAxisDateTime;
    /// <summary>
    ///     Gets the device pixel ratio (physical-to-logical pixel density) of the display.
    /// </summary>
    public float Density { get; private set; } = 1.0f;

    /// <summary>
    ///     Returns the active date-grouping level based on the current X-axis view range and available canvas width.
    /// </summary>
    public NTDateGroupingLevel GetActiveDateGroupingLevel() {
        if (!IsXAxisDateTime || !XAxis.EnableAutoDateGrouping) {
            return NTDateGroupingLevel.None;
        }

        var (min, max) = GetXRange(XAxis as NTAxisOptions<TData>, true);
        var plotWidth = LastPlotArea.Width > 0f
            ? LastPlotArea.Width
            : Math.Max(1f, _lastWidth * Math.Max(0.1f, Density));

        return XAxis.ResolveDateGroupingLevel(min, max, plotWidth, Math.Max(0.1f, Density));
    }

    private bool _hasDraggedLegend;
    private bool _isDraggingLegend;
    private bool _isHoveringLegend;
    // The full text of the shortened axis label under the pointer, shown in a plain tooltip.
    private string? _hoveredAxisLabel;
    // The legend scroll region last sent to the browser, which needs it to stop page scrolling over the legend.
    private SKRect _sentLegendScrollRegion;
    // The canvas cursor style written by the last render (assigned in NTChart.razor).
    private string? _renderedCanvasStyle;
    private NTBaseSeries<TData>? _lastHoverNotifiedSeries;
    private string? _lastHoverNotifiedLegendKey;
    private int? _lastHoverNotifiedPointIndex;
    private long _lastHoverHitTimestamp;
    private int _hoverMissStreak;
    private float _lastHeight;
    private double _lastRenderTimeMs;
    private float _lastWidth;
    private SKPoint _legendDragStartMousePos;
    private SKPoint _legendDragStartOffset;
    private ElementReference _interactionHost;
    private NTChartInterop? _chartInterop;
    private DotNetObjectReference<NTChart<TData>>? _objRef;
    private long _lastUiRefreshTimestamp;
    private long _lastInteractionTimestamp;
    private IComponent? _skiaView;
    private NTChartLabelTooltip? _labelTooltip;
    private bool _viewReady;
    private bool _drawQueued;
    private bool _drawRequested;
    private bool _renderLoopEnabled;
    private bool _isVisible = true;
    private bool _hitTestDirty = true;
    private SKPoint? _lastHitTestPoint;
    private SKRect _lastHitTestArea;
    private SKPicture? _axesPicture;
    private SKPicture? _titlePicture;
    private bool _axesPictureDirty = true;
    private bool _titlePictureDirty = true;
    private (bool XPan, bool YPan, bool XZoom, bool YZoom)? _lastUiInteractions;
    private SKRect _cachedPlotArea;
    private SKRect _titlePictureArea;
    private SKRect _titleRemainingArea;
    private (SKRect Area, (double Min, double Max) X, (decimal Min, decimal Max) Y, (decimal Min, decimal Max)? SecondaryY)? _axesPictureKey;

    // Per-frame range caches: axes, scaling and every series ask for the same ranges many times per frame.
    // Cleared when a frame starts and whenever geometry changes (RequestDraw(geometryChanged: true)).
    private bool _useFrameRangeCache;
    private (double Min, double Max)? _frameXRange;
    private (double Min, double Max)? _framePaddedXRange;
    private readonly List<(NTAxisOptions<TData>? Axis, bool Padded, (decimal Min, decimal Max) Range)> _frameYRanges = [];

    // Cached paints and fonts to avoid allocations in render loop
    private SKPaint? _debugBgPaint;
    private SKPaint? _debugTextPaint;
    private SKFont? _debugFont;
    private SKPaint? _treeMapGroupPaint;
    private SKFont? _treeMapGroupFont;
    private SKPaint? _annotationLinePaint;
    private SKPaint? _annotationFillPaint;
    private SKPaint? _annotationTextPaint;
    private SKPaint? _annotationLabelBgPaint;
    private SKFont? _annotationFont;
    private SKPathEffect? _annotationDashEffect;
    private float _annotationDash;

    /// <summary>
    ///     Exports the current chart as a PNG image.
    /// </summary>
    /// <param name="fileName">The name of the file to download. Defaults to "[Title].png" or "chart.png".</param>
    /// <returns>A <see cref="Task" /> representing the export operation.</returns>
    public async Task ExportAsPngAsync(string? fileName = null) {
        if (_lastWidth <= 0 || _lastHeight <= 0) {
            return;
        }

        var info = new SKImageInfo((int)_lastWidth, (int)_lastHeight);
        using var surface = SKSurface.Create(info);
        if (surface == null) {
            return;
        }

        OnPaintSurface(surface.Canvas, info);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data == null) {
            return;
        }

        await using var stream = data.AsStream();
        await JSRuntime.DownloadFileFromStreamAsync(stream, fileName ?? $"{TitleOptions?.Title ?? "chart"}.png");
    }

    /// <summary>
    ///     Returns a list of all unique X values across all visible cartesian series in first-seen order:
    ///     series in registration order, then data order within each series.
    /// </summary>
    public List<object> GetAllXValues() {
        if (_cachedAllX != null) {
            return _cachedAllX;
        }

        // Categories keep first-seen order: series in registration order, then data order.
        var allX = new List<object>();
        var seen = new HashSet<object>();
        foreach (var s in Series) {
            if (s.IsEffectivelyVisible) {
                s.RegisterXValues(allX, seen);
            }
        }

        _cachedAllX = allX;
        return _cachedAllX;
    }

    /// <summary>
    ///     Returns a list of all unique Y values across all cartesian series, sorted.
    /// </summary>
    public List<object> GetAllYValues() {
        if (_cachedAllY != null) {
            return _cachedAllY;
        }

        var allY = new HashSet<object>();
        foreach (var s in Series.Where(s => s.IsEffectivelyVisible)) {
            s.RegisterYValues(allY);
        }

        _cachedAllY = allY.OrderBy(y => y).ToList();
        return _cachedAllY;
    }

    /// <summary>
    ///     Converts a raw X data value to a scaled numeric coordinate used for rendering.
    /// </summary>
    /// <param name="originalX">The original X value from the data source.</param>
    /// <returns>A <see cref="double" /> representing the scaled X coordinate.</returns>
    public double GetScaledXValue(object? originalX) {
        if (originalX == null) {
            return 0;
        }

        if (XAxis?.IsCategorical == true) {
            if (_cachedXIndexMap is null) {
                var allX = GetAllXValues();
                var map = new Dictionary<object, int>(allX.Count);
                for (var i = 0; i < allX.Count; i++) {
                    map.Add(allX[i], i);
                }
                _cachedXIndexMap = map;
            }

            return _cachedXIndexMap.TryGetValue(originalX, out var index) ? index : 0;
        }

        if (originalX is DateTime dt) {
            return dt.Ticks;
        }
        return originalX is IConvertible convertible ? convertible.ToDouble(null) : 0;
    }

    /// <summary>
    ///     Converts a raw Y data value to a scaled decimal coordinate used for rendering.
    /// </summary>
    /// <param name="originalY">The original Y value from the data source.</param>
    /// <returns>A <see cref="decimal" /> representing the scaled Y coordinate.</returns>
    public decimal GetScaledYValue(object? originalY) {
        if (originalY == null) {
            return 0;
        }

        if (originalY is DateTime dt) {
            return dt.Ticks;
        }
        return originalY is IConvertible convertible ? convertible.ToDecimal(null) : 0;
    }

    /// <summary>
    ///     Calculates the X data range for the given axis across all visible cartesian series.
    /// </summary>
    /// <param name="axis">The axis whose range to calculate, or <see langword="null" /> to use the current X axis.</param>
    /// <param name="padded">When <see langword="true" />, applies <see cref="RangePadding" /> to the result.</param>
    /// <returns>A tuple containing the minimum and maximum X values.</returns>
    public (double Min, double Max) GetXRange(NTAxisOptions<TData>? axis, bool padded = false) {
        if (!_useFrameRangeCache) {
            return CalculateXRange(padded);
        }

        return padded
            ? _framePaddedXRange ??= CalculateXRange(true)
            : _frameXRange ??= CalculateXRange(false);
    }

    private (double Min, double Max) CalculateXRange(bool padded) {
        var hasSeries = false;
        var hasHorizontalBars = false;
        var hasVerticalBars = false;
        var hasCellSeries = false;
        var hasViewRange = false;
        var hasValueAxisMinimum = false;
        double viewMin = 0, viewMax = 0, valueAxisMinimum = 0;
        foreach (var s in Series) {
            if (s is not NTCartesianSeries<TData> { IsEffectivelyVisible: true } series) {
                continue;
            }

            hasSeries = true;
            hasCellSeries |= series is NTHeatMapSeries<TData> or NTBoxPlotSeries<TData>;
            if (series is NTBarSeries<TData> bar) {
                if (bar.Orientation == NTChartOrientation.Horizontal) {
                    hasHorizontalBars = true;
                    if (bar.ValueAxisMinimum is { } minimum) {
                        valueAxisMinimum = hasValueAxisMinimum ? Math.Min(valueAxisMinimum, (double)minimum) : (double)minimum;
                        hasValueAxisMinimum = true;
                    }
                }
                else if (bar.Orientation == NTChartOrientation.Vertical) {
                    hasVerticalBars = true;
                }
            }

            if (series.GetViewXRange() is { } view) {
                // Same NaN handling as Enumerable.Min/Max: a NaN minimum wins, NaN maximums are skipped.
                if (!hasViewRange || view.Min < viewMin || double.IsNaN(view.Min)) {
                    viewMin = view.Min;
                }
                if (!hasViewRange || view.Max > viewMax || double.IsNaN(viewMax)) {
                    viewMax = view.Max;
                }
                hasViewRange = true;
            }
        }

        if (!hasSeries) {
            return (0, 1);
        }

        if (XAxis.IsCategorical && !hasHorizontalBars) {
            var count = GetAllXValues().Count;
            if (count == 0) {
                return (0, 1);
            }

            // A lone category sits at index 0, so center it instead of leaving it on the left edge.
            double min = count == 1 ? -0.5 : 0;
            double max = count == 1 ? 0.5 : Math.Max(1, count - 1);

            if (hasViewRange) {
                min = viewMin;
                max = viewMax;
            }

            if (!padded || hasViewRange) {
                return NormalizeRange(min, max);
            }

            var padding = Math.Max(1, max - min) * RangePadding;
            // Bars, heat map cells and boxes need at least half-category edge padding so the first/last are not clipped.
            if (hasVerticalBars || hasCellSeries) {
                padding = Math.Max(padding, 0.5);
            }
            return NormalizeRange(min - padding, max + padding);
        }

        double dataMin = double.MaxValue;
        double dataMax = double.MinValue;

        foreach (var s in Series) {
            if (s is NTCartesianSeries<TData> { IsEffectivelyVisible: true } series && series.GetXRange() is { } range) {
                dataMin = Math.Min(dataMin, range.Min);
                dataMax = Math.Max(dataMax, range.Max);
            }
        }

        if (hasViewRange) {
            dataMin = viewMin;
            dataMax = viewMax;
        }
        else if (hasHorizontalBars) {
            // Horizontal bar value axis floor: default to 0 for all-positive, otherwise data min.
            // Can be overridden by ValueAxisMinimum on NTBarSeries.
            if (hasValueAxisMinimum) {
                dataMin = valueAxisMinimum;
            }
            else if (dataMin > 0) {
                dataMin = 0;
            }
        }

        if (dataMin == double.MaxValue || dataMax == double.MinValue) {
            return (0, 1);
        }

        if (!padded || hasViewRange) {
            return NormalizeRange(dataMin, dataMax);
        }

        if (dataMax - dataMin <= double.Epsilon) {
            // Padding a zero-width range by a fraction of nothing leaves it collapsed; widen it as the unpadded range is.
            return NormalizeRange(dataMin, dataMax);
        }

        var rangePadding = (dataMax - dataMin) * RangePadding;

        if (hasHorizontalBars) {
            if (dataMin >= 0) {
                // All-positive horizontal bars should start at the axis with no left padding.
                return NormalizeRange(dataMin, dataMax + rangePadding);
            }

            if (dataMax <= 0) {
                // All-negative horizontal bars should end at the axis with no right padding.
                return NormalizeRange(dataMin - rangePadding, dataMax);
            }
        }

        return NormalizeRange(dataMin - rangePadding, dataMax + rangePadding);
    }

    /// <summary>
    ///     Calculates the Y data range for the given axis across all visible cartesian series.
    /// </summary>
    /// <param name="axis">The axis whose range to calculate, or <see langword="null" /> to use the primary Y axis.</param>
    /// <param name="padded">When <see langword="true" />, applies <see cref="RangePadding" /> to the result.</param>
    /// <returns>A tuple containing the minimum and maximum Y values.</returns>
    public (decimal Min, decimal Max) GetYRange(NTAxisOptions<TData>? axis, bool padded = false) {
        if (!_useFrameRangeCache) {
            return CalculateYRange(axis, padded);
        }

        foreach (var entry in _frameYRanges) {
            if (ReferenceEquals(entry.Axis, axis) && entry.Padded == padded) {
                return entry.Range;
            }
        }

        var range = CalculateYRange(axis, padded);
        _frameYRanges.Add((axis, padded, range));
        return range;
    }

    private (decimal Min, decimal Max) CalculateYRange(NTAxisOptions<TData>? axis, bool padded) {
        var useSecondaryAxis = axis is not null && SecondaryYAxis is not null && ReferenceEquals(axis, SecondaryYAxis);
        var absoluteMinimum = (axis as INTYAxis<TData>)?.AbsoluteMinimum;

        var hasSeries = false;
        var hasHorizontalBars = false;
        var hasVerticalBars = false;
        var hasViewRange = false;
        var hasValueAxisMinimum = false;
        decimal viewMin = 0, viewMax = 0, valueAxisMinimum = 0;
        foreach (var s in Series) {
            if (s is not NTCartesianSeries<TData> { IsEffectivelyVisible: true } series || series.UseSecondaryYAxis != useSecondaryAxis) {
                continue;
            }

            hasSeries = true;
            if (series is NTBarSeries<TData> bar) {
                if (bar.Orientation == NTChartOrientation.Horizontal) {
                    hasHorizontalBars = true;
                }
                else if (bar.Orientation == NTChartOrientation.Vertical) {
                    hasVerticalBars = true;
                    if (bar.ValueAxisMinimum is { } minimum) {
                        valueAxisMinimum = hasValueAxisMinimum ? Math.Min(valueAxisMinimum, minimum) : minimum;
                        hasValueAxisMinimum = true;
                    }
                }
            }

            if (series.GetViewYRange() is { } view) {
                viewMin = hasViewRange ? Math.Min(viewMin, view.Min) : view.Min;
                viewMax = hasViewRange ? Math.Max(viewMax, view.Max) : view.Max;
                hasViewRange = true;
            }
        }

        if (!hasSeries) {
            return (0, 1);
        }

        decimal min = decimal.MaxValue;
        decimal max = decimal.MinValue;

        var xAxisOptions = XAxis as NTAxisOptions<TData>;
        var hasXViewRange = xAxisOptions is not null && HasViewRange(xAxisOptions);
        var viewXRange = hasXViewRange ? GetXRange(xAxisOptions, true) : (Min: 0d, Max: 0d);

        foreach (var s in Series) {
            if (s is not NTCartesianSeries<TData> { IsEffectivelyVisible: true } series || series.UseSecondaryYAxis != useSecondaryAxis) {
                continue;
            }

            var yRange = hasXViewRange ? series.GetYRange(viewXRange.Min, viewXRange.Max) : series.GetYRange();
            if (!yRange.HasValue) {
                continue;
            }

            min = Math.Min(min, yRange.Value.Min);
            max = Math.Max(max, yRange.Value.Max);
        }

        if (hasViewRange) {
            min = viewMin;
            max = viewMax;
        }

        // Bar chart value axis floor: default to 0 for all-positive, otherwise data min.
        // Can be overridden by ValueAxisMinimum on NTBarSeries.
        if (!hasViewRange && hasVerticalBars) {
            if (hasValueAxisMinimum) {
                min = valueAxisMinimum;
            }
            else if (min > 0) {
                min = 0;
            }
        }

        if (min == decimal.MaxValue || max == decimal.MinValue) {
            return (0, 1);
        }

        if (!padded || hasViewRange) {
            return NormalizeYRange(min, max, absoluteMinimum);
        }

        if (max == min && !hasHorizontalBars) {
            return NormalizeYRange(min, max, absoluteMinimum);
        }

        var rangePadding = (max - min) * (decimal)RangePadding;
        if (hasVerticalBars) {
            // Keep the lower bound anchored for bar charts (0/data-min/override-min),
            // and only pad the top.
            return NormalizeYRange(min, max + rangePadding, absoluteMinimum);
        }

        // Horizontal bar charts use Y as the category axis and need half-category edge padding.
        if (hasHorizontalBars) {
            rangePadding = Math.Max(rangePadding, 0.5m);
        }
        return NormalizeYRange(min - rangePadding, max + rangePadding, absoluteMinimum);
    }
    /// <summary>
    ///     Invoked by the browser when the active theme changes; resolves updated theme colors and triggers a redraw.
    /// </summary>
    [JSInvokable]
    public Task OnThemeChanged() => InvokeAsync(async () => {
        if (DisposalStarted) {
            return;
        }
        await ResolveColorsAsync();
        if (DisposalStarted) {
            return;
        }
        InvalidateAppearance();
        RequestDraw(geometryChanged: true);
    });

    /// <summary>
    ///     Resets the view to the default range.
    /// </summary>
    public void ResetView() {
        foreach (var s in Series) {
            s.ResetView();
        }
        RequestDraw(geometryChanged: true);
        StateHasChanged();
    }

    /// <summary>
    ///     Applies an explicit X-axis view range to all visible cartesian series in the chart.
    /// </summary>
    /// <param name="min">The minimum X value for the view range, or <see langword="null" /> to clear the range.</param>
    /// <param name="max">The maximum X value for the view range, or <see langword="null" /> to clear the range.</param>
    /// <param name="resetYRange">When <see langword="true" />, clears per-series Y view ranges so they refit to the new X window.</param>
    public void SetViewXRange(double? min, double? max, bool resetYRange = true) {
        foreach (var series in Series.OfType<NTCartesianSeries<TData>>().Where(s => s.IsEffectivelyVisible)) {
            series.SetViewXRange(min, max);
            if (resetYRange) {
                series.SetViewYRange(null, null);
            }
        }

        RequestDraw(geometryChanged: true);
        StateHasChanged();
    }

    /// <summary>
    ///     Converts a data X value to a canvas X pixel coordinate within the given plot area.
    /// </summary>
    /// <param name="x">The scaled X value to convert.</param>
    /// <param name="plotArea">The bounding rectangle of the plot area on the canvas.</param>
    /// <returns>The pixel X coordinate as a <see cref="float" />.</returns>
    public float ScaleX(double x, SKRect plotArea) {
        var (min, max) = GetXRange(XAxis as NTAxisOptions<TData>, true);
        var scale = (XAxis as NTAxisOptions<TData>)?.Scale ?? NTAxisScale.Linear;

        double t;
        if (scale == NTAxisScale.Logarithmic) {
            min = Math.Max(0.000001, min);
            max = Math.Max(min * 1.1, max);
            x = Math.Max(min, x);
            t = (Math.Log10(x) - Math.Log10(min)) / (Math.Log10(max) - Math.Log10(min));
        }
        else {
            var range = max - min;
            if (range <= 0) {
                return plotArea.Left;
            }
            t = (x - min) / range;
        }

        const float p = 3f;
        var left = plotArea.Left + p;
        var width = plotArea.Width - (p * 2);
        return (float)(left + (t * width));
    }

    /// <summary>
    ///     Converts a canvas X pixel coordinate back to a data X value.
    /// </summary>
    /// <param name="coord">The pixel X coordinate on the canvas.</param>
    /// <param name="plotArea">The bounding rectangle of the plot area on the canvas.</param>
    /// <returns>The corresponding data X value as a <see cref="double" />.</returns>
    public double ScaleXInverse(float coord, SKRect plotArea) {
        var (min, max) = GetXRange(XAxis as NTAxisOptions<TData>, true);
        var scale = (XAxis as NTAxisOptions<TData>)?.Scale ?? NTAxisScale.Linear;

        const float p = 3f;
        var left = plotArea.Left + p;
        var width = plotArea.Width - (p * 2);
        var t = width <= 0 ? 0 : (coord - left) / width;

        if (scale == NTAxisScale.Logarithmic) {
            min = Math.Max(0.000001, min);
            max = Math.Max(min * 1.1, max);
            return Math.Pow(10, Math.Log10(min) + (t * (Math.Log10(max) - Math.Log10(min))));
        }

        return min + (t * (max - min));
    }



    /// <summary>
    ///     Converts a data Y value to a canvas Y pixel coordinate using the primary Y axis.
    /// </summary>
    /// <param name="y">The decimal Y value to convert.</param>
    /// <param name="plotArea">The bounding rectangle of the plot area on the canvas.</param>
    /// <returns>The pixel Y coordinate as a <see cref="float" />.</returns>
    public float ScaleY(decimal y, SKRect plotArea) => ScaleY(y, YAxis as NTAxisOptions<TData>, plotArea);

    internal float ScaleY(decimal y, NTAxisOptions<TData>? axis, SKRect plotArea) {
        var (min, max) = GetYRange(axis, true);
        var absoluteMinimum = (axis as INTYAxis<TData>)?.AbsoluteMinimum;
        var scale = axis?.Scale ?? NTAxisScale.Linear;

        if (absoluteMinimum.HasValue && y < absoluteMinimum.Value) {
            y = absoluteMinimum.Value;
        }

        double t;
        if (scale == NTAxisScale.Logarithmic) {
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

    /// <summary>
    ///     Converts a screen coordinate back to a data Y value.
    /// </summary>
    public decimal ScaleYInverse(float coord, NTAxisOptions<TData>? axis, SKRect plotArea) {
        var (min, max) = GetYRange(axis, true);
        var scale = axis?.Scale ?? NTAxisScale.Linear;

        double t;
        var (topPadding, bottomPadding) = GetVerticalRenderPadding(min);
        var bottom = plotArea.Bottom - bottomPadding;
        var height = plotArea.Height - topPadding - bottomPadding;
        t = height <= 0 ? 0 : (bottom - coord) / height;

        if (scale == NTAxisScale.Logarithmic) {
            var dMin = Math.Max(0.000001, (double)min);
            var dMax = Math.Max(dMin * 1.1, (double)max);
            return (decimal)Math.Pow(10, Math.Log10(dMin) + (t * (Math.Log10(dMax) - Math.Log10(dMin))));
        }
        return min + ((decimal)t * (max - min));
    }

    private static (float Top, float Bottom) GetVerticalRenderPadding(decimal min) {
        const float topPadding = 3f;
        const float defaultBottomPadding = 3f;
        const float zeroFloorBottomPadding = 9f;

        return min == 0m
            ? (topPadding, zeroFloorBottomPadding)
            : (topPadding, defaultBottomPadding);
    }

    internal void RegisterSeries(NTBaseSeries<TData> series) {
        if (!Series.Contains(series)) {
            Series.Add(series);
            InvalidateDataCaches();
        }

        ValidateState();
    }



    /// <summary>
    ///     Gets or sets the title configuration for the chart. Set to <see langword="null" /> to hide the title.
    /// </summary>
    [Parameter]
    public NTTitleOptions? TitleOptions { get; set; }

    /// <summary>
    ///    Validates the current state of the chart and its components.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the chart state is invalid.</exception>
    private void ValidateState() {
        if (Series.Count == 0) {
            return;
        }


        if (Series.Select(s => s.CoordinateSystem).Distinct().Count() > 1) {
            throw new InvalidOperationException("All series in the chart must use the same coordinate system.");
        }

        _chartCoordSystem = Series[0].CoordinateSystem;
        if (!Series.All(s => s.CoordinateSystem == _chartCoordSystem)) {
            throw new InvalidOperationException("All series in the chart must use the same coordinate system.");
        }

        // Validate XValue types across series
        Type? commonXType = null;
        foreach (var series in Series) {
            var firstItem = series.Data?.FirstOrDefault();
            if (firstItem != null) {
                var xVal = series.XValue(firstItem);
                if (xVal != null) {
                    var currentType = xVal.GetType();
                    if (commonXType == null) {
                        commonXType = currentType;
                    }
                    else if (commonXType != currentType) {
                        throw new InvalidOperationException("All series in the chart must have the same X value type.");
                    }
                }
            }
        }

        if (_chartCoordSystem == ChartCoordinateSystem.Cartesian) {
            var cartesianSeries = Series.Select(s => s as NTCartesianSeries<TData>).Where(s => s is not null).ToArray();
            if (cartesianSeries.Length != Series.Count) {
                throw new InvalidOperationException("All series must be of type NTCartesianSeries when using Cartesian coordinate system.");
            }

            // Horizontal bar charts can only be combined with other horizontal bar series.
            var barSeries = cartesianSeries.OfType<NTBarSeries<TData>>().ToList();
            var hasHorizontalBars = barSeries.Any(s => s.Orientation == NTChartOrientation.Horizontal);
            if (hasHorizontalBars) {
                var onlyHorizontalBars = (barSeries.Count == Series.Count) &&
                                         barSeries.All(s => s.Orientation == NTChartOrientation.Horizontal);
                if (!onlyHorizontalBars) {
                    throw new InvalidOperationException("Horizontal bar series can only be combined with other horizontal bar series.");
                }
            }

            // Panning/Zooming validation
            var firstInteractions = cartesianSeries[0]!.Interactions;
            if (!cartesianSeries.All(s => s!.Interactions == firstInteractions)) {
                throw new InvalidOperationException("All cartesian series must have the same interaction configurations (Pan/Zoom flags) to ensure consistent behavior across shared axes.");
            }
        }
    }

    internal SKColor GetPaletteColor(int index) => _resolvedColors.TryGetValue(Palette[index % Palette.Count].Background, out var skColor) ? skColor : SKColors.Gray;

    internal SKColor GetPaletteTextColor(int index) {
        var color = Palette[index % Palette.Count].Text;
        if (_resolvedColors.TryGetValue(color, out var skColor)) {
            return skColor;
        }

        return NTChartTokens.ContrastingTextColor(GetPaletteColor(index));
    }

    internal SKColor GetSeriesColor(NTBaseSeries<TData> series) {
        var color = series.Color;
        if (!color.HasValue) {
            var index = GetSeriesIndex(series);
            if (index >= 0) {
                color = Palette[index % Palette.Count].Background;
            }
        }

        return color.HasValue && _resolvedColors.TryGetValue(color.Value, out var skColor) ? skColor : SKColors.Gray;
    }

    internal int GetSeriesIndex(NTBaseSeries<TData> series) => Series.IndexOf(series);

    internal SKColor GetSeriesTextColor(NTBaseSeries<TData> series) {
        if (series.TextColor.HasValue) {
            return GetThemeColor(series.TextColor.Value);
        }

        var index = GetSeriesIndex(series);
        if (index >= 0) {
            var color = Palette[index % Palette.Count].Text;
            if (_resolvedColors.TryGetValue(color, out var skColor)) {
                return skColor;
            }
        }

        // Final fallback: black or white, whichever contrasts more with the series color
        return NTChartTokens.ContrastingTextColor(GetSeriesColor(series));
    }

    /// <summary>
    ///     Resolves a <see cref="NTColor" /> enum value to its corresponding SkiaSharp <see cref="SKColor" />.
    /// </summary>
    /// <param name="color">The theme color to resolve.</param>
    /// <returns>The resolved <see cref="SKColor" />, or <see cref="SKColors.Black" /> if not yet resolved.</returns>
    public SKColor GetThemeColor(NTColor color) => _resolvedColors.TryGetValue(color, out var skColor) ? skColor : SKColors.Black;

    internal void UnregisterSeries(NTBaseSeries<TData> series) {
        if (Series.Contains(series)) {
            Series.Remove(series);
            InvalidateDataCaches();
        }
    }

    internal void InvalidateDataCaches() {
        _cachedAllX = null;
        _cachedAllY = null;
        _cachedXIndexMap = null;
        _cachedIsXAxisDateTime = null;
        RequestDraw(geometryChanged: true);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing) {
        _axesPicture?.Dispose();
        _titlePicture?.Dispose();
        _title?.Dispose();
        _defaultXAxis.Dispose();
        _defaultYAxis.Dispose();
        _defaultFont?.Dispose();
        _regularFont?.Dispose();
        _debugBgPaint?.Dispose();
        _debugTextPaint?.Dispose();
        _debugFont?.Dispose();
        _treeMapGroupPaint?.Dispose();
        _treeMapGroupFont?.Dispose();
        _annotationLinePaint?.Dispose();
        _annotationFillPaint?.Dispose();
        _annotationTextPaint?.Dispose();
        _annotationLabelBgPaint?.Dispose();
        _annotationFont?.Dispose();
        _annotationDashEffect?.Dispose();
        _extensionPaint?.Dispose();
        _extensionFont?.Dispose();
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore() {
        try {
            if (_chartInterop is not null) {
                await _chartInterop.DisposeAsync();
            }
        }
        finally {
            _objRef?.Dispose();
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender) {
        _viewReady = true;
        if (firstRender) {
            _objRef = DotNetObjectReference.Create(this);
            _chartInterop = new NTChartInterop(JSRuntime);
            Density = await _chartInterop.InitializeAsync(_interactionHost, _objRef, IsXZoomEnabled || IsYZoomEnabled);
            await ResolveColorsAsync();
            if (!DisposalStarted) {
                InvalidateAppearance();
                RequestDraw(geometryChanged: true);
            }
        }
        else if (_chartInterop is not null) {
            await _chartInterop.UpdateInteractionsAsync(IsXZoomEnabled || IsYZoomEnabled);
        }
        if (_drawRequested) {
            RequestDraw();
        }
        var interactions = (IsXPanEnabled, IsYPanEnabled, IsXZoomEnabled, IsYZoomEnabled);
        if (_lastUiInteractions != interactions && !DisposalStarted) {
            _lastUiInteractions = interactions;
            StateHasChanged();
        }
    }

    /// <summary>
    ///     Invoked by the JavaScript wheel event handler with native wheel event data.
    /// </summary>
    /// <param name="e">The native wheel event arguments from the browser.</param>
    [JSInvokable]
    public void OnNativeWheel(NTNativeWheelEventArgs e) {
        OnWheel(new WheelEventArgs {
            OffsetX = e.OffsetX,
            OffsetY = e.OffsetY,
            DeltaX = e.DeltaX,
            DeltaY = e.DeltaY,
            CtrlKey = e.CtrlKey,
            ShiftKey = e.ShiftKey,
            AltKey = e.AltKey,
            MetaKey = e.MetaKey,
            Type = "wheel"
        });
    }

    /// <summary>
    ///     Handles a mouse click on the chart canvas, dispatching to legend items or series as appropriate.
    /// </summary>
    /// <param name="e">The mouse event arguments.</param>
    protected virtual void OnClick(MouseEventArgs e) {
        if (_hasDraggedLegend) {
            _hasDraggedLegend = false;
            return;
        }

        var point = new SKPoint((float)e.OffsetX * Density, (float)e.OffsetY * Density);

        if (Legend != null && Legend.Visible && Legend.Position != LegendPosition.None) {
            var clickedItem = Legend.GetItemAtPoint(point);

            if (clickedItem != null) {
                if (clickedItem.InteractsWithChart && clickedItem.Series != null) {
                    clickedItem.Series.ToggleLegendItem(clickedItem);
                    RequestUiRefresh(force: true);
                }
                return;
            }
        }

        var hit = HitTestSeriesAtPoint(point, LastPlotArea);
        if (hit.Series is not null) {
            var clickArgs = new NTSeriesClickEventArgs<TData> {
                Series = hit.Series,
                PointIndex = hit.Index,
                DataPoint = hit.Data,
                PointerPosition = point,
                MouseEvent = e
            };

            var refreshRequested = false;
            var suppressPointClick = false;
            if (hit.Series is NTLineSeries<TData> lineSeries) {
                refreshRequested = lineSeries.HandleDateGroupClick(clickArgs, out suppressPointClick);
            }

            if (!suppressPointClick) {
                hit.Series.NotifyClick(clickArgs);
            }

            if (refreshRequested) {
                RequestUiRefresh(force: true);
            }
        }
    }

    /// <summary>
    ///     Handles a mouse button press on the chart canvas, initiating panning or legend drag as appropriate.
    /// </summary>
    /// <param name="e">The mouse event arguments.</param>
    protected virtual void OnMouseDown(MouseEventArgs e) {
        var point = new SKPoint((float)e.OffsetX * Density, (float)e.OffsetY * Density);

        if (HoveredSeries is { IsPressed: false } hoveredSeries) {
            hoveredSeries.IsPressed = true;
            RequestDraw();
        }

        if (Legend != null && Legend.Visible && Legend.Position == LegendPosition.Floating) {
            var rect = Legend.LastDrawArea.Width > 0 && Legend.LastDrawArea.Height > 0
                ? Legend.LastDrawArea
                : Legend.GetFloatingRect(LastPlotArea, Density);
            if (rect.Contains(point)) {
                _isDraggingLegend = true;
                _hasDraggedLegend = false;
                _legendDragStartMousePos = point;
                _legendDragStartOffset = Legend.FloatingOffset
                    ?? new SKPoint(rect.Left - LastPlotArea.Left, rect.Top - LastPlotArea.Top);
                return;
            }
        }

        if (_chartCoordSystem == ChartCoordinateSystem.TreeMap && _treeMapAreas.Count > 0) {
            for (var i = Series.Count - 1; i >= 0; i--) {
                var series = Series[i];
                if (!series.IsEffectivelyVisible) {
                    continue;
                }

                if (!_treeMapAreas.TryGetValue(series, out var seriesArea) ||
                    seriesArea.Width <= 0 ||
                    seriesArea.Height <= 0 ||
                    !seriesArea.Contains(point)) {
                    continue;
                }

                series.HandleMouseDown(e);
                break;
            }
        }
        else {
            DispatchToVisibleSeries(e, ChartInteractions.XPan | ChartInteractions.YPan, static (series, e) => series.HandleMouseDown(e));
        }

        _lastInteractionTimestamp = Stopwatch.GetTimestamp();
        RequestUiRefresh();
    }

    /// <summary>
    ///     Handles mouse movement over the chart canvas, updating hover state, panning, and legend dragging.
    /// </summary>
    /// <param name="e">The mouse event arguments.</param>
    protected virtual void OnMouseMove(MouseEventArgs e) {
        var nextMousePosition = new SKPoint((float)e.OffsetX * Density, (float)e.OffsetY * Density);
        if (LastMousePosition == nextMousePosition && !_isDraggingLegend && !IsAnySeriesPanning()) {
            return;
        }
        LastMousePosition = nextMousePosition;
        _hitTestDirty = true;

        if (_isDraggingLegend && Legend != null && LastPlotArea != default) {
            var currentPoint = nextMousePosition;

            // Check for a small movement threshold to allow clicking
            if (!_hasDraggedLegend) {
                var dx = currentPoint.X - _legendDragStartMousePos.X;
                var dy = currentPoint.Y - _legendDragStartMousePos.Y;
                if (Math.Sqrt((dx * dx) + (dy * dy)) > 5) {
                    _hasDraggedLegend = true;
                }
            }

            if (_hasDraggedLegend) {
                var deltaX = currentPoint.X - _legendDragStartMousePos.X;
                var deltaY = currentPoint.Y - _legendDragStartMousePos.Y;
                var newX = _legendDragStartOffset.X + deltaX;
                var newY = _legendDragStartOffset.Y + deltaY;
                Legend.FloatingOffset = new SKPoint(newX, newY);
                _lastInteractionTimestamp = Stopwatch.GetTimestamp();
                RequestUiRefresh();
            }
            return;
        }

        DispatchToVisibleSeries(e, ChartInteractions.XPan | ChartInteractions.YPan, static (series, e) => series.HandleMouseMove(e));

        _lastInteractionTimestamp = Stopwatch.GetTimestamp();
        RequestDraw(geometryChanged: IsAnySeriesPanning());
    }

    /// <summary>
    ///     Handles the mouse leaving the chart canvas, clearing all hover and interaction state.
    /// </summary>
    /// <param name="e">The mouse event arguments.</param>
    protected virtual void OnMouseOut(MouseEventArgs e) {
        if (_lastHoverNotifiedSeries is not null) {
            _lastHoverNotifiedSeries.NotifyHoverLeave(new NTSeriesHoverLeaveEventArgs<TData> {
                Series = _lastHoverNotifiedSeries,
                PointIndex = _lastHoverNotifiedPointIndex
            });
            _lastHoverNotifiedSeries = null;
            _lastHoverNotifiedPointIndex = null;
        }

        ClearPressed();
        LastMousePosition = null;
        HoveredSeries = null;
        HoveredPointIndex = null;
        HoveredDataPoint = null;
        HoveredLegendItem = null;
        _isHoveringLegend = false;
        _hoveredAxisLabel = null;
        _hoverMissStreak = 0;
        RequestUiRefresh(force: true);
    }

    // Releases the pressed state layer on every series that still shows it; a pressed state only changes canvas pixels.
    private void ClearPressed() {
        var cleared = false;
        for (var i = 0; i < Series.Count; i++) {
            if (Series[i].IsPressed) {
                Series[i].IsPressed = false;
                cleared = true;
            }
        }
        if (cleared) {
            RequestDraw();
        }
    }

    /// <summary>
    ///     Handles a mouse button release on the chart canvas, finalizing panning or legend drag.
    /// </summary>
    /// <param name="e">The mouse event arguments.</param>
    protected virtual void OnMouseUp(MouseEventArgs e) {
        DispatchToVisibleSeries(e, ChartInteractions.XPan | ChartInteractions.YPan, static (series, e) => series.HandleMouseUp(e));
        _isDraggingLegend = false;
        ClearPressed();
        _lastInteractionTimestamp = Stopwatch.GetTimestamp();
        RequestUiRefresh();
    }

    /// <summary>
    ///     Handles the SkiaSharp WebGL paint surface event by forwarding to the core paint method.
    /// </summary>
    /// <param name="e">The GL surface paint event arguments.</param>
    protected void OnPaintSurface(SKPaintGLSurfaceEventArgs e) => OnPaintSurface(e.Surface.Canvas, e.Info);

    /// <summary>
    ///     Handles the SkiaSharp software paint surface event by forwarding to the core paint method.
    /// </summary>
    /// <param name="e">The software surface paint event arguments.</param>
    protected void OnPaintSurface(SKPaintSurfaceEventArgs e) => OnPaintSurface(e.Surface.Canvas, e.Info);

    /// <summary>
    ///     Handles the paint surface event from the SkiaSharp view.
    /// </summary>
    protected void OnPaintSurface(SKCanvas canvas, SKImageInfo info) {
        if (DisposalStarted || info.Width <= 0 || info.Height <= 0) {
            return;
        }
        if (_lastWidth != info.Width || _lastHeight != info.Height) {
            _axesPictureDirty = true;
            _titlePictureDirty = true;
            _hitTestDirty = true;
        }
        _drawRequested = false;
        _hitTestDirty |= _renderLoopEnabled;

        var sw = DebugView ? Stopwatch.StartNew() : null;

        _lastWidth = info.Width;
        _lastHeight = info.Height;

        _treeMapAreas.Clear();

        var totalArea = new SKRect(0, 0, info.Width, info.Height);
        var renderArea = new SKRect(
            left: Margin.Left * Density,
            top: Margin.Top * Density,
            right: info.Width - (Margin.Right * Density),
            bottom: info.Height - (Margin.Bottom * Density));

        var context = new NTRenderContext {
            Canvas = canvas,
            Info = info,
            TotalArea = totalArea,
            Density = Density,
            DefaultFont = DefaultFont,
            RegularFont = RegularFont,
            TextColor = GetThemeColor(TextColor),
            PlotArea = renderArea
        };

        canvas.Clear(GetThemeColor(BackgroundColor));

        // A bottom legend centers under the previous frame's plot area, which does not exist yet on the first frame.
        var settleLegend = Legend is { Visible: true, Position: LegendPosition.Bottom } && LastPlotArea.Width <= 0;

        ClearFrameRanges();
        _useFrameRangeCache = true;
        try {
            foreach (var order in RenderOrders) {
                if (order is RenderOrdered.Axis && _chartCoordSystem is ChartCoordinateSystem.Cartesian) {
                    renderArea = RenderAxes(context, renderArea);
                    continue;
                }

                if (order is RenderOrdered.Series) {
                    context.PlotArea = renderArea;
                    LastPlotArea = renderArea;

                    if (_chartCoordSystem == ChartCoordinateSystem.TreeMap) {
                        CalculateTreeMapAreas(renderArea);
                    }

                    PerformHitTesting(context, renderArea);

                    var renderSeries = _renderSeries;
                    renderSeries.Clear();
                    foreach (var renderable in _renderablesByOrder[order]) {
                        if (renderable is NTBaseSeries<TData> { IsEffectivelyVisible: true } visibleSeries) {
                            renderSeries.Add(visibleSeries);
                        }
                    }

                    if (HoveredSeries is not null && renderSeries.Count > 1) {
                        var hoveredIndex = renderSeries.IndexOf(HoveredSeries);
                        if (hoveredIndex >= 0 && hoveredIndex < renderSeries.Count - 1) {
                            var hovered = renderSeries[hoveredIndex];
                            renderSeries.RemoveAt(hoveredIndex);
                            renderSeries.Add(hovered);
                        }
                    }

                    foreach (var series in renderSeries) {

                        var seriesArea = GetSeriesRenderArea(series, renderArea, totalArea);
                        if (seriesArea.Width <= 0 || seriesArea.Height <= 0) {
                            continue;
                        }

                        if (_chartCoordSystem == ChartCoordinateSystem.Cartesian) {
                            canvas.Save();
                            canvas.ClipRect(seriesArea);
                            series.Render(context, seriesArea);
                            canvas.Restore();
                        }
                        else {
                            series.Render(context, seriesArea);
                        }
                    }

                    if (_chartCoordSystem == ChartCoordinateSystem.TreeMap) {
                        RenderTreeMapGroupLabels(context);
                    }

                    continue;
                }

                if (order is RenderOrdered.Annotation) {
                    context.PlotArea = renderArea;
                    LastPlotArea = renderArea;
                    RenderAnnotations(context, renderArea);
                    continue;
                }

                foreach (var renderable in _renderablesByOrder[order]) {
                    renderArea = ReferenceEquals(renderable, _title)
                        ? RenderTitle(context, renderArea)
                        : renderable.Render(context, renderArea);
                }
            }
        }
        finally {
            _useFrameRangeCache = false;
        }

        _labelTooltip?.Show(LastMousePosition is null ? null : _hoveredAxisLabel);
        SyncLegendScrollRegion();

        if (settleLegend && LastPlotArea.Width > 0) {
            OnPaintSurface(canvas, info);
            return;
        }

        if (sw != null) {
            sw.Stop();
            _lastRenderTimeMs = sw.Elapsed.TotalMilliseconds;
            RenderDebugInfo(context);
        }
        SetRenderLoop(_isVisible && AnySeriesRequiresAnimationFrame());
    }
    private ChartCoordinateSystem _chartCoordSystem;

    private bool IsAnySeriesPanning() {
        foreach (var series in Series) {
            if (series.IsPanning) {
                return true;
            }
        }

        return false;
    }

    private bool AnySeriesRequiresAnimationFrame() {
        foreach (var series in Series) {
            if (series.RequiresAnimationFrame) {
                return true;
            }
        }

        return false;
    }

    private void PerformHitTesting(NTRenderContext context, SKRect plotArea) {
        if (!LastMousePosition.HasValue) {
            return;
        }

        // Skip hover hit-testing while panning to avoid expensive per-frame path checks.
        if (IsAnySeriesPanning()) {
            return;
        }

        var mousePoint = LastMousePosition.Value;
        if (!_hitTestDirty && _lastHitTestPoint == mousePoint && _lastHitTestArea == plotArea) {
            return;
        }
        _hitTestDirty = false;
        _lastHitTestPoint = mousePoint;
        _lastHitTestArea = plotArea;
        _hoveredAxisLabel = _chartCoordSystem == ChartCoordinateSystem.Cartesian
            ? (XAxis as NTAxisOptions<TData>)?.GetTruncatedLabelAt(mousePoint)
                ?? (YAxis as NTAxisOptions<TData>)?.GetTruncatedLabelAt(mousePoint)
                ?? (SecondaryYAxis as NTAxisOptions<TData>)?.GetTruncatedLabelAt(mousePoint)
            : null;
        var wasHoveringLegend = _isHoveringLegend;
        _isHoveringLegend = Legend is { Visible: true } && Legend.Position != LegendPosition.None && Legend.LastDrawArea.Contains(mousePoint);
        if (wasHoveringLegend != _isHoveringLegend) {
            RefreshHover();
        }

        // Check legend items for hover (if legend is present)
        if (Legend != null && Legend.Visible && Legend.Position != LegendPosition.None) {
            var hoveredLegendItem = Legend.GetItemAtPoint(mousePoint);
            if (hoveredLegendItem?.Series is not null && hoveredLegendItem.InteractsWithChart) {
                if (!hoveredLegendItem.IsVisible) {
                    // A hidden item emphasizes nothing; it only keeps its own legend hover state layer.
                    var previousLegendItem = HoveredLegendItem;
                    ClearHoveredState(mousePoint);
                    HoveredLegendItem = hoveredLegendItem;
                    if (!ReferenceEquals(previousLegendItem, hoveredLegendItem)) {
                        RefreshHover();
                    }
                    return;
                }

                SetHoveredState(
                    hoveredLegendItem.Series,
                    hoveredLegendItem.Index,
                    GetLegendHoverDataPoint(hoveredLegendItem),
                    mousePoint,
                    hoveredLegendItem);
                return;
            }
        }

        var (hoveredSeries, hoveredPointIndex, hoveredDataPoint) = HitTestSeriesAtPoint(mousePoint, plotArea);

        if (hoveredSeries != null) {
            SetHoveredState(hoveredSeries, hoveredPointIndex, hoveredDataPoint, mousePoint);
            return;
        }

        // Suppress transient tooltip flicker from occasional one-frame hit-test misses.
        if (HoveredSeries != null && plotArea.Contains(mousePoint)) {
            _hoverMissStreak++;
            var elapsedTicks = Stopwatch.GetTimestamp() - _lastHoverHitTimestamp;
            var graceTicks = Stopwatch.Frequency / 20L; // ~50 ms
            if (_hoverMissStreak < 2 && elapsedTicks <= graceTicks) {
                _hitTestDirty = true;
                RequestDraw();
                return;
            }
        }

        ClearHoveredState(mousePoint);
    }

    private void SetHoveredState(NTBaseSeries<TData> hoveredSeries, int? hoveredPointIndex, TData? hoveredDataPoint, SKPoint mousePoint, LegendItemInfo<TData>? hoveredLegendItem = null) {
        var cursorChanged = HoveredSeries is null || IsHoveredSeriesClickable(HoveredSeries) != IsHoveredSeriesClickable(hoveredSeries);
        HoveredSeries = hoveredSeries;
        HoveredPointIndex = hoveredPointIndex;
        HoveredDataPoint = hoveredDataPoint;
        HoveredLegendItem = hoveredLegendItem;
        _hoverMissStreak = 0;
        _lastHoverHitTimestamp = Stopwatch.GetTimestamp();

        var hoveredLegendKey = hoveredLegendItem?.Key;
        if (!ReferenceEquals(_lastHoverNotifiedSeries, hoveredSeries) ||
            _lastHoverNotifiedPointIndex != hoveredPointIndex ||
            !string.Equals(_lastHoverNotifiedLegendKey, hoveredLegendKey, StringComparison.Ordinal)) {
            _lastHoverNotifiedSeries?.NotifyHoverLeave(new NTSeriesHoverLeaveEventArgs<TData> {
                Series = _lastHoverNotifiedSeries,
                PointIndex = _lastHoverNotifiedPointIndex
            });

            hoveredSeries.NotifyHoverEnter(new NTSeriesHoverEnterEventArgs<TData> {
                Series = hoveredSeries,
                PointIndex = hoveredPointIndex,
                DataPoint = hoveredDataPoint,
                PointerPosition = mousePoint
            });

            _lastHoverNotifiedSeries = hoveredSeries;
            _lastHoverNotifiedPointIndex = hoveredPointIndex;
            _lastHoverNotifiedLegendKey = hoveredLegendKey;
        }
        if (cursorChanged) {
            RefreshHover();
        }
    }

    private void ClearHoveredState(SKPoint mousePoint) {
        var cursorChanged = HoveredSeries is not null;
        HoveredSeries = null;
        HoveredPointIndex = null;
        HoveredDataPoint = null;
        HoveredLegendItem = null;
        _hoverMissStreak = 0;

        if (_lastHoverNotifiedSeries is not null) {
            _lastHoverNotifiedSeries.NotifyHoverLeave(new NTSeriesHoverLeaveEventArgs<TData> {
                Series = _lastHoverNotifiedSeries,
                PointIndex = _lastHoverNotifiedPointIndex,
                PointerPosition = mousePoint
            });
            _lastHoverNotifiedSeries = null;
            _lastHoverNotifiedPointIndex = null;
            _lastHoverNotifiedLegendKey = null;
        }
        if (cursorChanged) {
            RefreshHover();
        }
    }

    private static TData? GetLegendHoverDataPoint(LegendItemInfo<TData> legendItem) {
        if (legendItem.Series is null || !legendItem.Index.HasValue || legendItem.Index.Value < 0) {
            return null;
        }

        return legendItem.Series.Data.ElementAtOrDefault(legendItem.Index.Value);
    }

    private (NTBaseSeries<TData>? Series, int? Index, TData? Data) HitTestSeriesAtPoint(SKPoint point, SKRect plotArea) {
        var canHitTestGlobalPlot = plotArea.Contains(point);
        for (var i = Series.Count - 1; i >= 0; i--) {
            var series = Series[i];
            if (!series.IsEffectivelyVisible) {
                continue;
            }

            (int Index, TData? Data)? hit = null;
            if (_chartCoordSystem == ChartCoordinateSystem.TreeMap) {
                if (!_treeMapAreas.TryGetValue(series, out var treeMapArea) ||
                    treeMapArea.Width <= 0 ||
                    treeMapArea.Height <= 0 ||
                    !treeMapArea.Contains(point)) {
                    continue;
                }

                hit = series.HitTest(point, treeMapArea);
            }
            else {
                if (!canHitTestGlobalPlot) {
                    break;
                }

                // Hit-test where the series is drawn: a pie beside a side legend is centered on the canvas, not the plot area.
                hit = series.HitTest(point, GetSeriesRenderArea(series, plotArea, new SKRect(0, 0, _lastWidth, _lastHeight)));
            }

            if (hit is not null) {
                return (series, hit.Value.Index, hit.Value.Data);
            }
        }

        return (null, null, null);
    }

    private void RenderAnnotations(NTRenderContext context, SKRect plotArea) {
        if (Annotations.Count == 0 || plotArea.Width <= 0 || plotArea.Height <= 0) {
            return;
        }

        InitializeAnnotationPaints(context);

        foreach (var annotation in Annotations) {
            var renderCustomOnly = annotation.Type == NTChartAnnotationType.Custom || _chartCoordSystem != ChartCoordinateSystem.Cartesian;
            if (renderCustomOnly) {
                InvokeCustomAnnotationRenderer(context, plotArea, annotation);
                continue;
            }

            var opacity = Math.Clamp(annotation.Opacity, 0f, 1f);
            var strokeColor = ResolveAnnotationColor(annotation.StrokeColor, opacity);
            var fillThemeColor = annotation.FillColor ?? annotation.StrokeColor;
            var fillOpacity = annotation.FillColor.HasValue ? opacity : opacity * 0.18f;
            var fillColor = ResolveAnnotationColor(fillThemeColor, fillOpacity);
            var textBaseColor = annotation.TextColor is NTColor annotationTextColor
                ? GetThemeColor(annotationTextColor)
                : GetThemeColor(TextColor);
            var textColor = textBaseColor.WithAlpha((byte)Math.Clamp((int)(255f * opacity), 0, 255));
            var labelBackground = fillColor.WithAlpha((byte)Math.Clamp(Math.Max((int)fillColor.Alpha, 140), 0, 255));

            _annotationLinePaint!.Color = strokeColor;
            _annotationLinePaint.StrokeWidth = Math.Max(1f, annotation.StrokeWidth * context.Density);
            _annotationFillPaint!.Color = fillColor;

            var hasClip = annotation.ClipToPlotArea;
            if (hasClip) {
                context.Canvas.Save();
                context.Canvas.ClipRect(plotArea);
            }

            try {
                switch (annotation.Type) {
                    case NTChartAnnotationType.XLine: {
                        var x = ScaleAnnotationX(annotation.X, plotArea);
                        if (!x.HasValue) {
                            break;
                        }

                        DrawAnnotationLine(context.Canvas, new SKPoint(x.Value, plotArea.Top), new SKPoint(x.Value, plotArea.Bottom), annotation, context.Density);
                        DrawAnnotationLabel(context, annotation, annotation.Label, x.Value + (annotation.LabelOffsetX * context.Density), plotArea.Top + (14f * context.Density) + (annotation.LabelOffsetY * context.Density), textColor, labelBackground, SKTextAlign.Center);
                        break;
                    }

                    case NTChartAnnotationType.XRange: {
                        var x1 = ScaleAnnotationX(annotation.X, plotArea);
                        var x2 = ScaleAnnotationX(annotation.X2, plotArea);
                        if (!x1.HasValue || !x2.HasValue) {
                            break;
                        }

                        var left = Math.Min(x1.Value, x2.Value);
                        var right = Math.Max(x1.Value, x2.Value);
                        var rangeRect = new SKRect(left, plotArea.Top, right, plotArea.Bottom);
                        context.Canvas.DrawRect(rangeRect, _annotationFillPaint);
                        DrawAnnotationLine(context.Canvas, new SKPoint(left, plotArea.Top), new SKPoint(left, plotArea.Bottom), annotation, context.Density);
                        DrawAnnotationLine(context.Canvas, new SKPoint(right, plotArea.Top), new SKPoint(right, plotArea.Bottom), annotation, context.Density);
                        DrawAnnotationLabel(context, annotation, annotation.Label, rangeRect.MidX + (annotation.LabelOffsetX * context.Density), plotArea.Top + (14f * context.Density) + (annotation.LabelOffsetY * context.Density), textColor, labelBackground, SKTextAlign.Center);
                        break;
                    }

                    case NTChartAnnotationType.YLine: {
                        var y = ScaleAnnotationY(annotation.Y, annotation.UseSecondaryYAxis, plotArea);
                        if (!y.HasValue) {
                            break;
                        }

                        DrawAnnotationLine(context.Canvas, new SKPoint(plotArea.Left, y.Value), new SKPoint(plotArea.Right, y.Value), annotation, context.Density);
                        DrawAnnotationLabel(context, annotation, annotation.Label, plotArea.Left + (8f * context.Density) + (annotation.LabelOffsetX * context.Density), y.Value - (6f * context.Density) + (annotation.LabelOffsetY * context.Density), textColor, labelBackground, SKTextAlign.Left);
                        break;
                    }

                    case NTChartAnnotationType.YRange: {
                        var y1 = ScaleAnnotationY(annotation.Y, annotation.UseSecondaryYAxis, plotArea);
                        var y2 = ScaleAnnotationY(annotation.Y2, annotation.UseSecondaryYAxis, plotArea);
                        if (!y1.HasValue || !y2.HasValue) {
                            break;
                        }

                        var top = Math.Min(y1.Value, y2.Value);
                        var bottom = Math.Max(y1.Value, y2.Value);
                        var rangeRect = new SKRect(plotArea.Left, top, plotArea.Right, bottom);
                        context.Canvas.DrawRect(rangeRect, _annotationFillPaint);
                        DrawAnnotationLine(context.Canvas, new SKPoint(plotArea.Left, top), new SKPoint(plotArea.Right, top), annotation, context.Density);
                        DrawAnnotationLine(context.Canvas, new SKPoint(plotArea.Left, bottom), new SKPoint(plotArea.Right, bottom), annotation, context.Density);
                        DrawAnnotationLabel(context, annotation, annotation.Label, plotArea.Left + (8f * context.Density) + (annotation.LabelOffsetX * context.Density), top + (14f * context.Density) + (annotation.LabelOffsetY * context.Density), textColor, labelBackground, SKTextAlign.Left);
                        break;
                    }

                    case NTChartAnnotationType.Point: {
                        var x = ScaleAnnotationX(annotation.X, plotArea);
                        var y = ScaleAnnotationY(annotation.Y, annotation.UseSecondaryYAxis, plotArea);
                        if (!x.HasValue || !y.HasValue) {
                            break;
                        }

                        var markerRadius = Math.Max(2f, annotation.MarkerSize * context.Density);
                        context.Canvas.DrawCircle(x.Value, y.Value, markerRadius, _annotationFillPaint);
                        context.Canvas.DrawCircle(x.Value, y.Value, markerRadius, _annotationLinePaint);
                        DrawAnnotationLabel(context, annotation, annotation.Label, x.Value + (annotation.LabelOffsetX * context.Density), y.Value - markerRadius - (8f * context.Density) + (annotation.LabelOffsetY * context.Density), textColor, labelBackground, SKTextAlign.Center);
                        break;
                    }

                    case NTChartAnnotationType.Text: {
                        var x = ScaleAnnotationX(annotation.X, plotArea);
                        var y = ScaleAnnotationY(annotation.Y, annotation.UseSecondaryYAxis, plotArea);
                        if (!x.HasValue || !y.HasValue) {
                            break;
                        }

                        DrawAnnotationLabel(context, annotation, annotation.Label, x.Value + (annotation.LabelOffsetX * context.Density), y.Value + (annotation.LabelOffsetY * context.Density), textColor, labelBackground, SKTextAlign.Center);
                        break;
                    }
                }
            }
            finally {
                if (hasClip) {
                    context.Canvas.Restore();
                }
            }

            if (annotation.CustomRenderer is not null) {
                InvokeCustomAnnotationRenderer(context, plotArea, annotation);
            }
        }
    }

    private void InitializeAnnotationPaints(NTRenderContext context) {
        _annotationLinePaint ??= new SKPaint {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };

        _annotationFillPaint ??= new SKPaint {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _annotationTextPaint ??= new SKPaint {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _annotationLabelBgPaint ??= new SKPaint {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _annotationFont ??= new SKFont {
            Typeface = context.RegularFont.Typeface
        };
    }

    private void InvokeCustomAnnotationRenderer(NTRenderContext context, SKRect plotArea, NTChartAnnotation annotation) {
        if (annotation.CustomRenderer is null) {
            return;
        }

        var hasClip = annotation.ClipToPlotArea;
        if (hasClip) {
            context.Canvas.Save();
            context.Canvas.ClipRect(plotArea);
        }

        try {
            annotation.CustomRenderer(new NTChartAnnotationRenderContext {
                Canvas = context.Canvas,
                PlotArea = plotArea,
                Density = context.Density,
                Annotation = annotation,
                ScaleX = value => ScaleAnnotationX(value, plotArea),
                ScaleY = (value, useSecondary) => ScaleAnnotationY(value, useSecondary, plotArea),
                ResolveThemeColor = GetThemeColor
            });
        }
        finally {
            if (hasClip) {
                context.Canvas.Restore();
            }
        }
    }

    private void DrawAnnotationLine(SKCanvas canvas, SKPoint start, SKPoint end, NTChartAnnotation annotation, float density) {
        if (_annotationLinePaint is null) {
            return;
        }

        if (annotation.DashLength > 0f) {
            var dash = Math.Max(1f, annotation.DashLength * density);
            if (_annotationDashEffect is null || _annotationDash != dash) {
                _annotationDashEffect?.Dispose();
                _annotationDashEffect = SKPathEffect.CreateDash([dash, dash], 0f);
                _annotationDash = dash;
            }
            _annotationLinePaint.PathEffect = _annotationDashEffect;
            canvas.DrawLine(start, end, _annotationLinePaint);
            _annotationLinePaint.PathEffect = null;
            return;
        }

        canvas.DrawLine(start, end, _annotationLinePaint);
    }

    private void DrawAnnotationLabel(
        NTRenderContext context,
        NTChartAnnotation annotation,
        string? text,
        float x,
        float y,
        SKColor textColor,
        SKColor backgroundColor,
        SKTextAlign align) {
        if (string.IsNullOrWhiteSpace(text) || _annotationTextPaint is null || _annotationLabelBgPaint is null || _annotationFont is null) {
            return;
        }

        _annotationTextPaint.Color = textColor;
        _annotationFont.Size = Math.Max(8f, annotation.FontSize * context.Density);

        var textWidth = _annotationFont.MeasureText(text);
        var textHeight = _annotationFont.Size;
        var padX = 6f * context.Density;
        var padY = 3f * context.Density;

        var left = align switch {
            SKTextAlign.Left => x - padX,
            SKTextAlign.Right => x - textWidth - padX,
            _ => x - (textWidth / 2f) - padX
        };
        var top = y - textHeight - padY;
        var rect = new SKRect(left, top, left + textWidth + (padX * 2f), top + textHeight + (padY * 2f));

        _annotationLabelBgPaint.Color = backgroundColor;
        context.Canvas.DrawRoundRect(rect, 4f * context.Density, 4f * context.Density, _annotationLabelBgPaint);

        var textX = align switch {
            SKTextAlign.Left => rect.Left + padX,
            SKTextAlign.Right => rect.Right - padX,
            _ => rect.MidX
        };
        var baseline = rect.Top + padY + _annotationFont.Size;
        context.Canvas.DrawText(text, textX, baseline, align, _annotationFont, _annotationTextPaint);
    }

    private float? ScaleAnnotationX(object? value, SKRect plotArea) {
        if (value is null) {
            return null;
        }

        var scaled = GetScaledXValue(value);
        if (double.IsNaN(scaled) || double.IsInfinity(scaled)) {
            return null;
        }

        return ScaleX(scaled, plotArea);
    }

    private float? ScaleAnnotationY(object? value, bool useSecondaryYAxis, SKRect plotArea) {
        if (value is null) {
            return null;
        }

        var scaled = GetScaledYValue(value);
        var axis = useSecondaryYAxis && SecondaryYAxis is NTAxisOptions<TData> secondary
            ? secondary
            : YAxis as NTAxisOptions<TData>;

        return ScaleY(scaled, axis, plotArea);
    }

    private SKColor ResolveAnnotationColor(NTColor color, float opacity) {
        var resolved = GetThemeColor(color);
        var alpha = (byte)Math.Clamp((int)(resolved.Alpha * Math.Clamp(opacity, 0f, 1f)), 0, 255);
        return resolved.WithAlpha(alpha);
    }


    private void RenderDebugInfo(NTRenderContext context) {
        _debugBgPaint ??= new SKPaint {
            Color = SKColors.Black.WithAlpha(160),
            Style = SKPaintStyle.Fill
        };
        context.Canvas.DrawRect(0, 0, context.Info.Width, 24 * context.Density, _debugBgPaint);

        _debugTextPaint ??= new SKPaint {
            Color = SKColors.White,
            IsAntialias = true
        };

        _debugFont ??= new SKFont(NTRobotoFonts.Regular, 12 * context.Density);
        _debugFont.Size = 12 * context.Density;

        context.Canvas.DrawText($"Render: {_lastRenderTimeMs:F2} ms", 10 * context.Density, 16 * context.Density, SKTextAlign.Left, _debugFont, _debugTextPaint);
    }

    /// <summary>
    ///     Handles a mouse wheel event on the chart canvas, forwarding to all visible series for zoom handling.
    /// </summary>
    /// <param name="e">The wheel event arguments.</param>
    protected virtual void OnWheel(WheelEventArgs e) {
        // A wheel over a legend that overflows scrolls its items instead of zooming.
        if (Legend?.ScrollBy(new SKPoint((float)e.OffsetX * Density, (float)e.OffsetY * Density), (float)e.DeltaX * Density, (float)e.DeltaY * Density) == true) {
            _hitTestDirty = true;
            RequestDraw();
            return;
        }

        DispatchToVisibleSeries(e, ChartInteractions.XZoom | ChartInteractions.YZoom, static (series, e) => series.HandleMouseWheel(e));
        _lastInteractionTimestamp = Stopwatch.GetTimestamp();
        RequestUiRefresh();
    }

    /// <summary>
    ///     Forwards a pointer event to every visible series. Only the first series that enables an interaction in
    ///     <paramref name="callbackMask"/> (or the first series when none does) raises the interaction callbacks, so a
    ///     gesture reports once per chart rather than once per series.
    /// </summary>
    private void DispatchToVisibleSeries<TArgs>(TArgs e, ChartInteractions callbackMask, Action<NTBaseSeries<TData>, TArgs> handle) {
        _interactionSeries.Clear();
        var callbackLeaderIndex = -1;
        foreach (var series in Series) {
            if (series.IsEffectivelyVisible) {
                if (callbackLeaderIndex < 0 && (series.Interactions & callbackMask) != ChartInteractions.None) {
                    callbackLeaderIndex = _interactionSeries.Count;
                }
                _interactionSeries.Add(series);
            }
        }
        callbackLeaderIndex = Math.Max(callbackLeaderIndex, 0);

        for (var i = 0; i < _interactionSeries.Count; i++) {
            _interactionSeries[i].SuppressInteractionCallbacks = i != callbackLeaderIndex;
            handle(_interactionSeries[i], e);
        }

        foreach (var series in _interactionSeries) {
            series.SuppressInteractionCallbacks = false;
        }
    }

    private void CalculateTreeMapAreas(SKRect plotArea) {
        _treeMapAreas.Clear();
        var treeMapSeries = Series.Where(s => s.CoordinateSystem == ChartCoordinateSystem.TreeMap && s.IsEffectivelyVisible).ToList();
        if (!treeMapSeries.Any()) {
            return;
        }

        var activeDrillSeries = treeMapSeries
            .OfType<ITreeMapDrillableSeries>()
            .FirstOrDefault(s => s.IsInDrilldown);
        if (activeDrillSeries is NTBaseSeries<TData> focusedSeries) {
            _treeMapAreas[focusedSeries] = plotArea;
            return;
        }

        if (treeMapSeries.Count == 1) {
            _treeMapAreas[treeMapSeries[0]] = plotArea;
            return;
        }

        var seriesData = treeMapSeries.Select(s => new SeriesLayoutItem(s, s.GetTotalValue())).ToList();
        var totalValue = seriesData.Sum(s => s.Value);
        if (totalValue <= 0) {
            totalValue = seriesData.Count;
            seriesData = treeMapSeries.Select(s => new SeriesLayoutItem(s, 1.0m)).ToList();
        }

        PartitionArea(seriesData, plotArea, totalValue, true);
    }

    private SKRect GetSeriesRenderArea(NTBaseSeries<TData> series, SKRect plotArea, SKRect totalArea) {
        if (series.CoordinateSystem == ChartCoordinateSystem.TreeMap) {
            if (_treeMapAreas.TryGetValue(series, out var area)) {
                if (_treeMapAreas.Count > 1) {
                    // Shave off top for series title
                    return new SKRect(area.Left, area.Top + 20, area.Right, area.Bottom);
                }
                return area;
            }

            return SKRect.Empty;
        }

        if (series.CoordinateSystem == ChartCoordinateSystem.Circular &&
            Legend != null && Legend.Visible && (Legend.Position == LegendPosition.Left || Legend.Position == LegendPosition.Right)) {
            var centerX = totalArea.MidX;
            var centerY = totalArea.MidY;

            var dx = Math.Min(centerX - plotArea.Left, plotArea.Right - centerX);
            var dy = Math.Min(centerY - plotArea.Top, plotArea.Bottom - centerY);

            // A wide legend reaches toward or past the canvas center, which would shrink or hide a canvas-centered pie,
            // so the pie centers in the plot area once that keeps less than half the radius the plot area allows.
            if (Math.Min(dx, dy) < Math.Min(plotArea.Width, plotArea.Height) / 4f) {
                return plotArea;
            }

            return new SKRect(centerX - dx, centerY - dy, centerX + dx, centerY + dy);
        }
        return plotArea;
    }

    private void PartitionArea(List<SeriesLayoutItem> items, SKRect area, decimal totalValue, bool horizontal) {
        if (!items.Any()) {
            return;
        }

        if (items.Count == 1) {
            _treeMapAreas[items[0].Series] = area;
            return;
        }

        var mid = items.Count / 2;
        var leftItems = items.Take(mid).ToList();
        var rightItems = items.Skip(mid).ToList();

        var leftValue = leftItems.Sum(x => x.Value);
        var rightValue = rightItems.Sum(x => x.Value);
        var total = leftValue + rightValue;

        if (total <= 0) {
            return;
        }

        if (horizontal) {
            var leftWidth = (float)(area.Width * (float)(leftValue / total));
            var leftArea = new SKRect(area.Left, area.Top, area.Left + leftWidth, area.Bottom);
            var rightArea = new SKRect(area.Left + leftWidth, area.Top, area.Right, area.Bottom);
            PartitionArea(leftItems, leftArea, leftValue, !horizontal);
            PartitionArea(rightItems, rightArea, rightValue, !horizontal);
        }
        else {
            var topHeight = (float)(area.Height * (float)(leftValue / total));
            var topArea = new SKRect(area.Left, area.Top, area.Right, area.Top + topHeight);
            var bottomArea = new SKRect(area.Left, area.Top + topHeight, area.Right, area.Bottom);
            PartitionArea(leftItems, topArea, leftValue, !horizontal);
            PartitionArea(rightItems, bottomArea, rightValue, !horizontal);
        }
    }

    private void RenderTreeMapGroupLabels(NTRenderContext context) {
        var canvas = context.Canvas;
        var treeMapSeries = Series.Where(s => s.CoordinateSystem == ChartCoordinateSystem.TreeMap && s.IsEffectivelyVisible).ToList();
        if (treeMapSeries.Count <= 1) {
            return;
        }

        _treeMapGroupPaint ??= new SKPaint {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        _treeMapGroupFont ??= new SKFont {
            Typeface = NTChartTokens.Typeface(NTTypography.TitleSmall)
        };
        _treeMapGroupFont.Size = NTChartTokens.Size(NTTypography.TitleSmall) * context.Density;

        foreach (var series in treeMapSeries) {
            if (!_treeMapAreas.TryGetValue(series, out var area)) {
                continue;
            }

            _treeMapGroupPaint.Color = GetSeriesTextColor(series).WithAlpha((byte)(255 * series.VisibilityFactor));

            var title = series.Title ?? "Series";
            // Measure text to make sure it fits
            var textWidth = _treeMapGroupFont.MeasureText(title);
            if (area.Width < textWidth + (10 * context.Density) || area.Height < (20 * context.Density)) {
                continue;
            }

            // Draw at top left of the area with a small offset
            canvas.DrawText(title, area.Left + (5 * context.Density), area.Top + (15 * context.Density), SKTextAlign.Left, _treeMapGroupFont, _treeMapGroupPaint);
        }
    }

    private async Task ResolveColorsAsync() {
        if (_chartInterop is null || DisposalStarted) {
            return;
        }
        var colorsToResolve = Enum.GetValues<NTColor>();
        var colors = await _chartInterop.GetThemeColorsAsync(colorsToResolve.Select(color => color.ToString()).ToArray());
        foreach (var color in colorsToResolve) {
            if (color is NTColor.Transparent) {
                _resolvedColors[color] = SKColors.Transparent;
                continue;
            }

            colors.TryGetValue(color.ToString(), out var hex);
            if (!string.IsNullOrEmpty(hex) && SKColor.TryParse(hex, out var skColor)) {
                _resolvedColors[color] = skColor;
            }
            else if (!_resolvedColors.ContainsKey(color)) {
                // A theme swap briefly leaves its variables empty; keep the last applied color and fall back only when none was ever resolved.
                _resolvedColors[color] = color is NTColor.Primary ? SKColors.RoyalBlue : SKColors.Gray;
            }
        }
    }

    /// <summary>
    ///     Converts a canvas Y pixel coordinate back to a data Y value using the primary Y axis.
    /// </summary>
    /// <param name="coord">The pixel Y coordinate on the canvas.</param>
    /// <param name="plotArea">The bounding rectangle of the plot area on the canvas.</param>
    /// <returns>The corresponding data Y value as a <see cref="decimal" />.</returns>
    public decimal ScaleYInverse(float coord, SKRect plotArea) => ScaleYInverse(coord, YAxis as NTAxisOptions<TData>, plotArea);

    private void ClearFrameRanges() {
        _frameXRange = null;
        _framePaddedXRange = null;
        _frameYRanges.Clear();
    }

    /// <summary>
    ///     Hover never changes geometry: redraw (the legend paints before hit testing runs) and re-render the markup only
    ///     when the canvas cursor it shows actually changes.
    /// </summary>
    private void RefreshHover() {
        RequestDraw();
        if (!string.Equals(CanvasStyle, _renderedCanvasStyle, StringComparison.Ordinal)) {
            _lastUiRefreshTimestamp = Stopwatch.GetTimestamp();
            StateHasChanged();
        }
    }

    private void RequestUiRefresh(bool force = false) {
        RequestDraw(geometryChanged: true);
        var now = Stopwatch.GetTimestamp();
        var sinceLast = now - _lastUiRefreshTimestamp;
        var minInterval = Stopwatch.Frequency / 30L; // cap UI rerenders to ~30 FPS during interaction.

        if (!force && sinceLast < minInterval) {
            return;
        }

        _lastUiRefreshTimestamp = now;
        StateHasChanged();
    }

    /// <summary>
    ///     Represents native wheel event data passed from the JavaScript interop layer.
    /// </summary>
    public sealed class NTNativeWheelEventArgs {
        /// <summary>Gets the X offset of the pointer relative to the chart element.</summary>
        public double OffsetX { get; init; }

        /// <summary>Gets the Y offset of the pointer relative to the chart element.</summary>
        public double OffsetY { get; init; }

        /// <summary>Gets the horizontal wheel delta.</summary>
        public double DeltaX { get; init; }

        /// <summary>Gets the vertical wheel delta.</summary>
        public double DeltaY { get; init; }

        /// <summary>Gets a value indicating whether the Ctrl key was held during the wheel event.</summary>
        public bool CtrlKey { get; init; }

        /// <summary>Gets a value indicating whether the Shift key was held during the wheel event.</summary>
        public bool ShiftKey { get; init; }

        /// <summary>Gets a value indicating whether the Alt key was held during the wheel event.</summary>
        public bool AltKey { get; init; }

        /// <summary>Gets a value indicating whether the Meta (Command/Windows) key was held during the wheel event.</summary>
        public bool MetaKey { get; init; }
    }

    /// <summary>
    ///     Determines whether any visible series has an active view range set for the given axis.
    /// </summary>
    /// <param name="axis">The axis to check for an active view range.</param>
    /// <returns><see langword="true" /> if at least one series has a view range on the axis; otherwise <see langword="false" />.</returns>
    public bool HasViewRange(NTAxisOptions<TData> axis) {
        var isXAxis = ReferenceEquals(axis, XAxis);
        var isSecondary = SecondaryYAxis is not null && ReferenceEquals(axis, SecondaryYAxis);
        foreach (var s in Series) {
            if (s is not NTCartesianSeries<TData> { IsEffectivelyVisible: true } series) {
                continue;
            }

            if (isXAxis ? series.GetViewXRange().HasValue : series.UseSecondaryYAxis == isSecondary && series.GetViewYRange().HasValue) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets whether any visible bar series is horizontal, which turns the X axis into a value axis.</summary>
    internal bool HasVisibleHorizontalBars() {
        foreach (var s in Series) {
            if (s is NTBarSeries<TData> { Orientation: NTChartOrientation.Horizontal, IsEffectivelyVisible: true }) {
                return true;
            }
        }

        return false;
    }

    private static (double Min, double Max) NormalizeRange(double min, double max) {
        if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max)) {
            return (0, 1);
        }

        if (max < min) {
            (min, max) = (max, min);
        }

        if (Math.Abs(max - min) <= double.Epsilon) {
            var delta = Math.Abs(min) > 1 ? Math.Abs(min * 0.01) : 1;
            return (min - delta, max + delta);
        }

        return (min, max);
    }

    private static (decimal Min, decimal Max) NormalizeRange(decimal min, decimal max) {
        if (max < min) {
            (min, max) = (max, min);
        }

        if (max == min) {
            var delta = Math.Abs(min) > 1 ? Math.Abs(min * 0.01m) : 1m;
            return (min - delta, max + delta);
        }

        return (min, max);
    }

    private static (decimal Min, decimal Max) NormalizeYRange(decimal min, decimal max, decimal? absoluteMinimum) {
        if (absoluteMinimum.HasValue) {
            min = Math.Max(min, absoluteMinimum.Value);
            max = Math.Max(max, absoluteMinimum.Value);
        }

        if (max < min) {
            (min, max) = (max, min);
        }

        if (max == min) {
            var delta = Math.Abs(min) > 1 ? Math.Abs(min * 0.01m) : 1m;
            return absoluteMinimum.HasValue
                ? (min, max + delta)
                : (min - delta, max + delta);
        }

        return (min, max);
    }

    private record SeriesLayoutItem(NTBaseSeries<TData> Series, decimal Value);
}
