using System;
using System.Windows;
using Glowline.Models;

namespace Glowline.Services;

/// <summary>
/// The look of the quick menu, the advanced menu and the builder. "Classic" is the soft, rounded glass
/// look; "Studio" is flat and dense, with sharp corners, filled selections and card sections. Both are
/// the same controls driven by a handful of resources, so switching is instant and needs no restart.
/// </summary>
public static class InterfaceStyleService
{
    public static InterfaceStyle Current { get; private set; } = InterfaceStyle.Classic;

    public static bool IsStudio => Current == InterfaceStyle.Studio;

    /// <summary>Raised after the resources changed, so windows can repaint what depends on the palette.</summary>
    public static event Action? Changed;

    public static void Apply(InterfaceStyle style)
    {
        if (!Enum.IsDefined(style)) style = InterfaceStyle.Classic;
        Current = style;
        if (Application.Current is not { } app) return;
        var s = style == InterfaceStyle.Studio;
        var r = app.Resources;
        r["UiRadiusPanel"] = new CornerRadius(s ? 6 : 18);
        r["UiRadiusMenu"] = new CornerRadius(s ? 6 : 16);
        r["UiRadiusWindow"] = new CornerRadius(s ? 6 : 12);
        r["UiRadiusControl"] = new CornerRadius(s ? 4 : 9);
        r["UiRadiusSegment"] = new CornerRadius(s ? 3 : 8);
        r["UiRadiusSegmentBar"] = new CornerRadius(s ? 5 : 11);
        r["UiRadiusSwitch"] = new CornerRadius(s ? 3 : 11);
        r["UiRadiusSwitchThumb"] = new CornerRadius(s ? 2 : 8);
        r["UiRadiusThumb"] = new CornerRadius(s ? 1.5 : 6);
        r["UiRadiusSection"] = new CornerRadius(s ? 8 : 0);
        r["UiThumbWidth"] = s ? 6d : 12d;
        r["UiThumbHeight"] = s ? 16d : 12d;
        r["UiSegFillOpacity"] = s ? 1d : 0d;
        r["UiSegRuleOpacity"] = s ? 0d : 1d;
        r["UiSectionBorder"] = s ? new Thickness(1) : new Thickness(0, 1, 0, 0);
        r["UiSectionPadding"] = s ? new Thickness(22, 18, 22, 20) : new Thickness(0, 26, 0, 28);
        r["UiSectionMargin"] = s ? new Thickness(0, 0, 0, 12) : new Thickness(0);
        r["UiSegBarBorder"] = s ? new Thickness(1) : new Thickness(0, 0, 0, 1);
        r["UiSegBarPadding"] = s ? new Thickness(2) : new Thickness(0);
        Changed?.Invoke();
    }
}
