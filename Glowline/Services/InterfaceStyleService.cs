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

    /// <summary>Studio and Terminal share the flat structure; only the palette, font and glow differ.</summary>
    public static bool IsStudio => Current != InterfaceStyle.Classic;

    public static bool IsTerminal => Current == InterfaceStyle.Terminal;

    public static bool IsApple => Current == InterfaceStyle.Apple;

    static readonly System.Windows.Media.Effects.DropShadowEffect SoftShadow = CreateShadow();

    static System.Windows.Media.Effects.DropShadowEffect CreateShadow()
    {
        var shadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = System.Windows.Media.Colors.Black,
            BlurRadius = 6,
            ShadowDepth = 1.5,
            Direction = 270,
            Opacity = 0.26,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        shadow.Freeze();
        return shadow;
    }

    static readonly System.Windows.Media.Effects.DropShadowEffect PhosphorGlow = CreateGlow();

    static System.Windows.Media.Effects.DropShadowEffect CreateGlow()
    {
        var glow = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = System.Windows.Media.Color.FromRgb(0x00, 0xFF, 0x41),
            BlurRadius = 9,
            ShadowDepth = 0,
            Opacity = 0.65,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        glow.Freeze();
        return glow;
    }

    /// <summary>Raised after the resources changed, so windows can repaint what depends on the palette.</summary>
    public static event Action? Changed;

    public static void Apply(InterfaceStyle style)
    {
        if (!Enum.IsDefined(style)) style = InterfaceStyle.Classic;
        Current = style;
        if (Application.Current is not { } app) return;
        var a = style == InterfaceStyle.Apple;
        var s = style != InterfaceStyle.Classic;
        var t = style == InterfaceStyle.Terminal;
        var r = app.Resources;
        // Apple: large soft radii, pill-shaped switches, a white sliding segment, thicker slider tracks.
        r["UiRadiusPanel"] = new CornerRadius(t ? 0 : a ? 16 : s ? 6 : 18);
        r["UiRadiusMenu"] = new CornerRadius(t ? 0 : a ? 14 : s ? 6 : 16);
        r["UiRadiusWindow"] = new CornerRadius(t ? 0 : a ? 12 : s ? 6 : 12);
        r["UiRadiusControl"] = new CornerRadius(t ? 0 : a ? 10 : s ? 4 : 9);
        r["UiRadiusSegment"] = new CornerRadius(t ? 0 : a ? 7 : s ? 3 : 8);
        r["UiRadiusSegmentBar"] = new CornerRadius(t ? 0 : a ? 9 : s ? 5 : 11);
        r["UiRadiusSwitch"] = new CornerRadius(t ? 0 : a ? 14 : s ? 3 : 11);
        r["UiRadiusSwitchThumb"] = new CornerRadius(t ? 0 : a ? 12 : s ? 2 : 8);
        r["UiRadiusThumb"] = new CornerRadius(t ? 0 : a ? 10 : s ? 1.5 : 6);
        r["UiRadiusSection"] = new CornerRadius(t ? 0 : a ? 12 : s ? 8 : 0);
        r["UiRadiusButton"] = new CornerRadius(t ? 0 : a ? 8 : 2);
        r["UiRadiusCheck"] = new CornerRadius(t ? 0 : a ? 6 : 2);
        r["UiRadiusTrack"] = new CornerRadius(a ? 2 : 0);
        r["UiFontFamily"] = new System.Windows.Media.FontFamily(t ? "Cascadia Mono, Consolas, Courier New" : "Segoe UI Variable Text, Segoe UI");
        r["UiGlow"] = t ? PhosphorGlow : a ? SoftShadow : (object?)null;
        r["UiThumbWidth"] = a ? 20d : s ? 6d : 12d;
        r["UiThumbHeight"] = a ? 20d : s ? 16d : 12d;
        r["UiSliderThumb"] = a ? 20d : 12d;
        r["UiTrackHeight"] = a ? 4d : 2d;
        r["UiSwitchWidth"] = a ? 46d : 40d;
        r["UiSwitchHeight"] = a ? 28d : 22d;
        r["UiSwitchThumb"] = a ? 24d : 16d;
        r["UiSwitchInsetLeft"] = a ? new Thickness(2, 0, 0, 0) : new Thickness(3, 0, 0, 0);
        r["UiSwitchInsetRight"] = a ? new Thickness(0, 0, 2, 0) : new Thickness(0, 0, 3, 0);
        r["UiSegFillOpacity"] = s ? 1d : 0d;
        r["UiSegRuleOpacity"] = s ? 0d : 1d;
        r["UiSectionBorder"] = a ? new Thickness(0) : s ? new Thickness(1) : new Thickness(0, 1, 0, 0);
        r["UiSectionPadding"] = a ? new Thickness(20, 16, 20, 18) : s ? new Thickness(22, 18, 22, 20) : new Thickness(0, 26, 0, 28);
        r["UiSectionMargin"] = a ? new Thickness(0, 0, 0, 14) : s ? new Thickness(0, 0, 0, 12) : new Thickness(0);
        r["UiSegBarBorder"] = a ? new Thickness(0) : s ? new Thickness(1) : new Thickness(0, 0, 0, 1);
        r["UiSegBarFullBorder"] = a ? new Thickness(0) : new Thickness(1);
        r["UiSegBarPadding"] = s ? new Thickness(2) : new Thickness(0);
        r["UiSectionNumberVisibility"] = a ? Visibility.Collapsed : Visibility.Visible;
        r["UiCheckVisibility"] = a ? Visibility.Collapsed : Visibility.Visible;
        r["UiSwitchVisibility"] = a ? Visibility.Visible : Visibility.Collapsed;
        r["UiCapitals"] = a ? System.Windows.FontCapitals.Normal : System.Windows.FontCapitals.AllSmallCaps;
        Changed?.Invoke();
    }
}
