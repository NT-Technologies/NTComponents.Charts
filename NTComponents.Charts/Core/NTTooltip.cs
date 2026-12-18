using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using NTComponents.Charts.Core.Series;
using SkiaSharp;
using System.ComponentModel;

namespace NTComponents.Charts.Core;

/// <summary>
///     Component for configuring chart tooltips.
/// </summary>
public class NTTooltip<TData> : ComponentBase, IRenderable, IDisposable where TData : class {

    /// <summary>
    ///     Gets or sets the parent chart instance provided via cascading parameter.
    /// </summary>
    [CascadingParameter]
    protected IChart<TData> Chart { get; set; } = default!;

    /// <summary>
    ///     Gets or sets whether tooltips are enabled.
    /// </summary>
    [Parameter]
    public bool Enabled { get; set; } = true;

    /// <summary>
    ///     Gets or sets the background color of the tooltip.
    /// </summary>
    [Parameter]
    public NTColor? BackgroundColor { get; set; }

    /// <summary>
    ///     Gets or sets the text color of the tooltip.
    /// </summary>
    [Parameter]
    public NTColor? TextColor { get; set; }

    /// <summary>
    ///     Gets or sets whether tooltip line labels are rendered.
    /// </summary>
    [Parameter]
    public bool ShowSeriesLabels { get; set; } = true;

    /// <summary>
    ///     Gets or sets whether hovering a line, area or point series lists every line, area and point series that has a value at
    ///     the same X. When <see langword="false"/>, only series with a point within <see cref="OverlapDistance"/> of the hovered
    ///     point are added, so overlapping points always show together.
    /// </summary>
    [Parameter]
    public bool ShowAllSeriesAtX { get; set; }

    /// <summary>
    ///     Gets or sets how close, in dp, another line, area or point series' point must be drawn to the hovered point to count as
    ///     overlapping it and join the tooltip. Measured between point centers; 0 only merges points drawn at the identical spot.
    /// </summary>
    [Parameter]
    public float OverlapDistance { get; set; } = 8f;

    /// <inheritdoc />
    [EditorBrowsable(EditorBrowsableState.Never)]
    public RenderOrdered RenderOrder => RenderOrdered.Tooltip;

    private TooltipInfo? _shown;
    private NTColor _background;
    private NTColor _text;

    /// <inheritdoc />
    protected override void OnInitialized() {
        base.OnInitialized();
        if (Chart is null) {
            return;
        }
        Chart.RegisterRenderable(this);
    }

    /// <inheritdoc />
    public void Dispose() => Chart?.UnregisterRenderable(this);

    /// <inheritdoc />
    public void Invalidate() {
    }

    // The tooltip is HTML in the top layer, not part of the canvas, so it can extend past the chart's edges. Each frame only
    // decides what it shows; the browser places it beside the pointer.
    /// <inheritdoc />
    public SKRect Render(NTRenderContext context, SKRect renderArea) {
        var series = Chart.HoveredSeries;
        var info = Enabled && Chart.HoveredDataPoint is { } data && Chart.LastMousePosition is not null && series is { Visible: true } ? GetTooltipInfo(series, data) : null;
        if (info?.Lines.Count == 0) {
            info = null;
        }

        var background = BackgroundColor ?? series?.TooltipBackgroundColor ?? Chart.TooltipBackgroundColor;
        var text = TextColor ?? series?.TooltipTextColor ?? Chart.TooltipTextColor;
        if (!IsShown(info) || background != _background || text != _text) {
            _shown = info;
            _background = background;
            _text = text;
            _ = InvokeAsync(StateHasChanged);
        }

        return renderArea;
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder) {
        builder.OpenElement(0, "nt-chart-tooltip");
        builder.AddAttribute(1, "class", "nt-chart-tooltip nt-chart-tooltip-rich");
        builder.AddAttribute(2, "popover", "manual");
        builder.AddAttribute(3, "role", "tooltip");
        builder.AddAttribute(4, "data-open", _shown is not null);
        builder.AddAttribute(5, "style", $"background-color: {_background.ToCssNTColorVariable()}; color: {_text.ToCssNTColorVariable()};");
        if (_shown is { } info) {
            if (!string.IsNullOrEmpty(info.Header)) {
                builder.OpenElement(6, "div");
                builder.AddAttribute(7, "class", "nt-chart-tooltip-header");
                builder.AddContent(8, info.Header);
                builder.CloseElement();
            }

            foreach (var line in info.Lines) {
                builder.OpenElement(9, "div");
                builder.AddAttribute(10, "class", "nt-chart-tooltip-line");
                builder.OpenElement(11, "span");
                builder.AddAttribute(12, "class", "nt-chart-tooltip-key");
                builder.AddAttribute(13, "style", FormattableString.Invariant($"background-color: rgb({line.Color.Red} {line.Color.Green} {line.Color.Blue} / {line.Color.Alpha / 255f:0.###});"));
                builder.CloseElement();
                if (ShowSeriesLabels && !string.IsNullOrWhiteSpace(line.Label)) {
                    builder.OpenElement(14, "span");
                    builder.AddAttribute(15, "class", "nt-chart-tooltip-label");
                    builder.AddContent(16, line.Label + ": ");
                    builder.CloseElement();
                }
                builder.OpenElement(17, "span");
                builder.AddAttribute(18, "class", "nt-chart-tooltip-value");
                builder.AddContent(19, line.Value);
                builder.CloseElement();
                builder.CloseElement();
            }
        }
        builder.CloseElement();
    }

    // Other line, area and point series join the hovered point's tooltip, in chart order: those with a point drawn within
    // OverlapDistance of the hovered point, or with ShowAllSeriesAtX every one that has a value at the hovered X.
    internal TooltipInfo GetTooltipInfo(NTBaseSeries<TData> hovered, TData data) {
        var info = hovered.GetTooltipInfo(data);
        if (hovered is not NTLineSeries<TData> hoveredLine || Chart is not NTChart<TData> chart || chart.HoveredLegendItem is not null) {
            return info;
        }

        var x = chart.GetScaledXValue(hoveredLine.XValue(data));
        var hoveredPoint = hoveredLine.GetDrawnPoint(data, chart.LastPlotArea);
        var margin = Math.Max(0f, OverlapDistance) * chart.Density;
        var lines = new List<TooltipLine>(info.Lines.Count);
        foreach (var series in chart.Series) {
            if (ReferenceEquals(series, hovered)) {
                lines.AddRange(info.Lines);
                continue;
            }

            if (series is not NTLineSeries<TData> { IsEffectivelyVisible: true } line) {
                continue;
            }

            var match = ShowAllSeriesAtX ? line.GetItemAtX(x) : hoveredPoint is { } point ? line.GetDrawnItemNear(point, margin, chart.LastPlotArea) : null;
            if (match is not null) {
                lines.AddRange(line.GetTooltipInfo(match).Lines);
            }
        }

        return lines.Count == info.Lines.Count ? info : new TooltipInfo { Header = info.Header, Lines = lines };
    }

    private bool IsShown(TooltipInfo? info) {
        if (info is null || _shown is null) {
            return info is null && _shown is null;
        }

        return info.Header == _shown.Header && info.Lines.Count == _shown.Lines.Count
            && info.Lines.Zip(_shown.Lines).All(pair => pair.First.Label == pair.Second.Label && pair.First.Value == pair.Second.Value && pair.First.Color == pair.Second.Color);
    }
}
