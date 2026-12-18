using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace NTComponents.Charts.Core;

/// <summary>
///     An M3 plain tooltip with the full text of a shortened axis label, shown in the top layer above the pointer so the
///     chart's edges never clip it.
/// </summary>
internal sealed class NTChartLabelTooltip : ComponentBase {
    private string? _text;

    /// <summary>Shows <paramref name="text" />, or hides the tooltip when it is <see langword="null" />.</summary>
    internal void Show(string? text) {
        if (text != _text) {
            _text = text;
            _ = InvokeAsync(StateHasChanged);
        }
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder) {
        builder.OpenElement(0, "nt-chart-tooltip");
        builder.AddAttribute(1, "class", "nt-chart-tooltip nt-chart-tooltip-plain");
        builder.AddAttribute(2, "data-variant", "plain");
        builder.AddAttribute(3, "popover", "manual");
        builder.AddAttribute(4, "role", "tooltip");
        builder.AddAttribute(5, "data-open", _text is not null);
        builder.AddContent(6, _text);
        builder.CloseElement();
    }
}
