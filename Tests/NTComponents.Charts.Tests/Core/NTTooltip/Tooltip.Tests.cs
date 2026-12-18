using Microsoft.AspNetCore.Components;
using NTComponents.Charts.Core;
using SkiaSharp;

namespace NTComponents.Charts.Tests.ChartCore;

public class NTTooltip_Tests : ChartTestBase {
    private static readonly SKColor Magenta = new(255, 0, 255);

    private static RenderFragment NoAxes() => Combine(XAxis<double>(p => p.X, Args(("Visible", false))), YAxis(Args(("Visible", false))));

    private static (int Index, Pt? Data)? Hit(SKPoint _, SKRect __) => (1, Sample[1]);

    private IRenderedComponent<NTChart<Pt>> TooltipChart(IDictionary<string, object>? tooltip = null, IDictionary<string, object>? series = null, Action<ComponentParameterCollectionBuilder<NTChart<Pt>>>? configure = null) =>
        RenderChart(Combine(NoAxes(), Tooltip(tooltip), Recording("a", hit: Hit, extra: series ?? Args(("Title", "Revenue")))), configure);

    private static async Task<SKBitmap> HoverAndPaint(IRenderedComponent<NTChart<Pt>> chart, double x, double y, int height = Height) {
        using var surface = await Paint(chart, height: height);
        await Move(chart, x, y);
        await Paint(chart, height: height, surface: surface);
        return Bitmap(surface);
    }

    // ---------- content ----------

    [Fact]
    public async Task Content_ComesFromTheHoveredSeriesWithHeaderValueAndSeriesColor() {
        TooltipInfo? seen = null;
        NTSeriesTooltipContext<Pt>? context = null;
        Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector = c => {
            context = c;
            seen = c.DefaultInfo;
            return c.DefaultInfo;
        };
        var chart = TooltipChart(series: Args(("Title", "Revenue"), ("TooltipInfoSelector", selector)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        seen.Should().NotBeNull();
        seen!.Header.Should().Be("1");
        seen.Lines.Should().ContainSingle();
        seen.Lines[0].Label.Should().Be("Revenue");
        seen.Lines[0].Value.Should().Be("40");
        seen.Lines[0].Color.Should().Be(SKColors.Red);
        context!.Series.Should().BeSameAs(chart.Instance.Series.Single());
        context.Data.Should().Be(Sample[1]);
        context.PointIndex.Should().Be(1);
        context.SegmentLabel.Should().BeNull();
    }

    [Fact]
    public async Task Content_SeriesWithoutTitleUsesTheGenericLabel() {
        TooltipInfo? seen = null;
        Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector = c => seen = c.DefaultInfo;
        var chart = TooltipChart(series: Args(("TooltipInfoSelector", selector)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        seen!.Lines[0].Label.Should().Be("Series");
    }

    [Fact]
    public async Task Content_DataLabelFormatShapesTheValue() {
        TooltipInfo? seen = null;
        Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector = c => seen = c.DefaultInfo;
        var chart = TooltipChart(series: Args(("DataLabelFormat", "{0:C0} USD"), ("TooltipInfoSelector", selector)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        seen!.Lines[0].Value.Should().Be(string.Format("{0:C0} USD", 40m));
    }

    [Fact]
    public async Task Content_HeaderUsesTheAxisFormatForDateValues() {
        TooltipInfo? seen = null;
        Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector = c => seen = c.DefaultInfo;
        var feb = new DateTime(2024, 2, 20);
        var data = new Pt[] { new("a", 0, 5m, new DateTime(2024, 1, 15)), new("b", 1, 7m, feb), new("c", 2, 3m, new DateTime(2024, 3, 25)) };
        var chart = RenderChart(Combine(XAxis<DateTime>(p => p.Date, Args(("Visible", false))), YAxis(Args(("Visible", false))), Tooltip(), DateRecording(data, selector)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        seen!.Header.Should().Be(feb.ToString("MM/dd/yyyy"));
    }

    private static RenderFragment DateRecording(Pt[] data, Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector) => builder => {
        builder.OpenComponent<RecordingSeries>(0);
        builder.AddAttribute(1, "Data", data);
        builder.AddAttribute(2, "XValue", (Func<Pt, object>)(p => p.Date));
        builder.AddAttribute(3, "YValueSelector", (Func<Pt, decimal>)(p => p.Y));
        builder.AddAttribute(4, "AnimationEnabled", false);
        builder.AddAttribute(5, "Hit", (Func<SKPoint, SKRect, (int Index, Pt? Data)?>)((_, _) => (1, data[1])));
        builder.AddAttribute(6, "TooltipInfoSelector", selector);
        builder.CloseComponent();
    };

    // ---------- top-layer element ----------

    private static AngleSharp.Dom.IElement Popup(IRenderedComponent<NTChart<Pt>> chart) => chart.Find("nt-chart-tooltip.nt-chart-tooltip-rich");

    [Fact]
    public async Task Tooltip_OpensOnlyWhileAPointIsHovered() {
        var chart = TooltipChart();
        using var surface = await Paint(chart);
        Popup(chart).HasAttribute("data-open").Should().BeFalse();

        await Move(chart, 300, 150);
        await Paint(chart, surface: surface);
        Popup(chart).HasAttribute("data-open").Should().BeTrue();

        await Fire(chart, h => h.MouseLeave());
        await Paint(chart, surface: surface);
        Popup(chart).HasAttribute("data-open").Should().BeFalse();
        Popup(chart).Children.Should().BeEmpty();
    }

    [Fact]
    public async Task Tooltip_IsATopLayerPopoverOutsideTheCanvasSoTheChartEdgesCannotClipIt() {
        var chart = TooltipChart();

        using var bitmap = await HoverAndPaint(chart, 600, 20);
        var popup = Popup(chart);

        popup.GetAttribute("popover").Should().Be("manual");
        popup.GetAttribute("role").Should().Be("tooltip");
        popup.Closest(".nt-chart-canvas-host").Should().BeNull();
        BoundsOf(bitmap, Magenta).Should().BeNull("nothing of the tooltip is painted on the canvas");
    }

    [Fact]
    public async Task DisabledTooltip_StaysClosed() {
        var chart = TooltipChart(Args(("Enabled", false)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        Popup(chart).HasAttribute("data-open").Should().BeFalse();
        chart.Instance.HoveredSeries.Should().NotBeNull("hover itself is independent of the tooltip");
    }

    [Fact]
    public async Task SelectorReturningNoLines_SuppressesTheTooltip() {
        Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector = _ => new TooltipInfo { Header = "x", Lines = [] };
        var chart = TooltipChart(series: Args(("TooltipInfoSelector", selector)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        Popup(chart).HasAttribute("data-open").Should().BeFalse();
    }

    // ---------- markup ----------

    [Fact]
    public async Task Markup_ShowsTheHeaderThenEachLineWithItsKeyLabelAndValue() {
        var chart = TooltipChart();

        using var bitmap = await HoverAndPaint(chart, 300, 150);
        var popup = Popup(chart);

        popup.QuerySelector(".nt-chart-tooltip-header")!.TextContent.Should().Be("1");
        var line = popup.QuerySelectorAll(".nt-chart-tooltip-line").Should().ContainSingle().Subject;
        line.QuerySelector(".nt-chart-tooltip-key")!.GetAttribute("style").Should().Contain("rgb(255 0 0 / 1)");
        line.QuerySelector(".nt-chart-tooltip-label")!.TextContent.Should().Be("Revenue: ");
        line.QuerySelector(".nt-chart-tooltip-value")!.TextContent.Should().Be("40");
    }

    [Fact]
    public async Task SelectorContent_ReplacesTheDefaultPayload() {
        var custom = new TooltipInfo { Header = null, Lines = [new TooltipLine { Label = "A", Value = "1", Color = SKColors.Lime }, new TooltipLine { Label = "B", Value = "2", Color = SKColors.Cyan.WithAlpha(128) }] };
        Func<NTSeriesTooltipContext<Pt>, TooltipInfo> selector = _ => custom;
        var chart = TooltipChart(series: Args(("TooltipInfoSelector", selector)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);
        var popup = Popup(chart);

        popup.QuerySelector(".nt-chart-tooltip-header").Should().BeNull();
        popup.QuerySelectorAll(".nt-chart-tooltip-value").Select(v => v.TextContent).Should().Equal("1", "2");
        popup.QuerySelectorAll(".nt-chart-tooltip-key").Select(k => k.GetAttribute("style")).Should().Equal(
            "background-color: rgb(0 255 0 / 1);", "background-color: rgb(0 255 255 / 0.502);");
    }

    [Fact]
    public async Task ShowSeriesLabels_False_ShowsOnlyTheValue() {
        var chart = TooltipChart(Args(("ShowSeriesLabels", false)));

        using var bitmap = await HoverAndPaint(chart, 300, 150);

        Popup(chart).QuerySelector(".nt-chart-tooltip-label").Should().BeNull();
        Popup(chart).QuerySelector(".nt-chart-tooltip-value")!.TextContent.Should().Be("40");
    }

    [Fact]
    public async Task RepaintingTheSameHover_DoesNotRerenderTheTooltip() {
        var chart = TooltipChart();
        using var surface = await HoverAndPaint(chart, 200, 150);
        var tooltip = chart.FindComponent<NTTooltip<Pt>>();
        var renders = tooltip.RenderCount;

        await Move(chart, 210, 155);
        await Paint(chart);
        await Paint(chart);

        tooltip.RenderCount.Should().Be(renders, "the browser follows the pointer; only new content re-renders");
    }

    // ---------- colors ----------

    [Fact]
    public async Task Colors_DefaultToTheChartTooltipThemeColors() {
        var chart = TooltipChart();

        using var bitmap = await HoverAndPaint(chart, 200, 150);

        Popup(chart).GetAttribute("style").Should().Be("background-color: var(--nt-color-surface-container); color: var(--nt-color-on-surface-variant);");
    }

    [Fact]
    public async Task Background_ChartLevelParameterOverridesTheTheme() {
        var chart = TooltipChart(configure: p => p.Add(c => c.TooltipBackgroundColor, NTColor.Secondary));

        using var bitmap = await HoverAndPaint(chart, 200, 150);

        Popup(chart).GetAttribute("style").Should().Contain("background-color: var(--nt-color-secondary)");
    }

    [Fact]
    public async Task Background_SeriesColorBeatsChartAndTooltipColorBeatsSeries() {
        var seriesLevel = TooltipChart(series: Args(("TooltipBackgroundColor", (NTColor?)NTColor.Secondary)));
        using var seriesBitmap = await HoverAndPaint(seriesLevel, 200, 150);
        Popup(seriesLevel).GetAttribute("style").Should().Contain("background-color: var(--nt-color-secondary)");

        var tooltipLevel = TooltipChart(Args(("BackgroundColor", (NTColor?)NTColor.Tertiary)), Args(("TooltipBackgroundColor", (NTColor?)NTColor.Secondary)));
        using var tooltipBitmap = await HoverAndPaint(tooltipLevel, 200, 150);
        Popup(tooltipLevel).GetAttribute("style").Should().Contain("background-color: var(--nt-color-tertiary)");
    }

    [Fact]
    public async Task TextColor_TooltipParameterOverridesTheChart() {
        var chart = TooltipChart(Args(("TextColor", (NTColor?)NTColor.OnSurface)));

        using var bitmap = await HoverAndPaint(chart, 200, 150);

        Popup(chart).GetAttribute("style").Should().Contain("color: var(--nt-color-on-surface);");
    }

    [Fact]
    public async Task Disposing_RemovesTheTooltipElement() {
        var chart = TooltipChart();
        using var surface = await HoverAndPaint(chart, 200, 150);

        chart.Render(p => p.Add(c => c.ChildContent, Combine(NoAxes(), Recording("a", hit: Hit))));
        await Paint(chart);

        chart.FindAll("nt-chart-tooltip.nt-chart-tooltip-rich").Should().BeEmpty();
    }

    [Fact]
    public void TooltipInfo_DefaultsToNoHeaderAndNoLines() {
        var info = new TooltipInfo();

        info.Header.Should().BeNull();
        info.Lines.Should().NotBeNull().And.BeEmpty();
    }
}
