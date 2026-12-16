using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Glowline.Models;

public enum DesignLayout { Adaptive, Lateral, Fusion, Minimal, Karaoke }
public enum DesignAlignment { Left, Center, Right }
public enum BackgroundKind { Solid, Gradient, CoverBlur, CoverSolid }
public enum ParticleKind { None, Dust, Stars, Sparks, Bubbles }
public enum LyricAnimation { Fade, Slide, Zoom, Bounce, Rise, Blur, Elastic, Pulse, Wave }
public enum VerseTransition { Fade, Slide, Roll, Scale, None }
public enum CoverAnimation { None, Float, Breathe, Tilt, Parallax, Beat }
public enum EasingKind { EaseOut, EaseInOut, Linear, Spring, Bounce }
public enum ChromeStyle { Rounded, Minimal, Hidden }
/// <summary>Cover: the song's own cover, animated and blurred (no file).</summary>
public enum VisualizerBackgroundKind { Color, Image, Gif, Video, Cover }

public enum VisualizerCreditsAnimation { Fade, Letters, LettersLoop }

public enum VisualizerVerseTransition { Fade, Slide, Rise, Scale, Blur, None }

public enum VisualizerLyricsColorMode { Auto, White, Black, Custom }

/// <summary>How the visualizer background fills the screen.</summary>
public enum VisualizerBackgroundFit { Cover, Contain, Stretch, Original }

/// <summary>Justify spreads the words of each wrapped line across the whole width (lyrics only).</summary>
public enum VisualizerTextAlign { Left, Center, Right, Justify }

public enum VisualizerTextCase { Normal, Upper, Lower }

public abstract class DesignModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void RaisePropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DesignProfile : DesignModel
{
    private int _schemaVersion = 1;
    private string _id = Guid.NewGuid().ToString("N");
    private string _name = "Mi diseño";
    private string _author = "";
    private string _description = "";
    private DesignLayout _layout = DesignLayout.Adaptive;
    private DesignPalette _palette = new();
    private DesignTypography _typography = new();
    private DesignLyrics _lyrics = new();
    private DesignArtwork _artwork = new();
    private DesignBackground _background = new();
    private DesignAnimations _animations = new();
    private DesignControls _controls = new();
    private DesignVisualizer _visualizer = new();
    private bool _reduceMotion;

    public int SchemaVersion { get => _schemaVersion; set => Set(ref _schemaVersion, value); }
    public string Id { get => _id; set => Set(ref _id, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Author { get => _author; set => Set(ref _author, value); }
    public string Description { get => _description; set => Set(ref _description, value); }
    public DesignLayout Layout { get => _layout; set => Set(ref _layout, value); }
    public DesignPalette Palette { get => _palette; set => Set(ref _palette, value); }
    public DesignTypography Typography { get => _typography; set => Set(ref _typography, value); }
    public DesignLyrics Lyrics { get => _lyrics; set => Set(ref _lyrics, value); }
    public DesignArtwork Artwork { get => _artwork; set => Set(ref _artwork, value); }
    public DesignBackground Background { get => _background; set => Set(ref _background, value); }
    public DesignAnimations Animations { get => _animations; set => Set(ref _animations, value); }
    public DesignControls Controls { get => _controls; set => Set(ref _controls, value); }
    public DesignVisualizer Visualizer { get => _visualizer; set => Set(ref _visualizer, value); }
    public bool ReduceMotion { get => _reduceMotion; set => Set(ref _reduceMotion, value); }
}

public sealed class DesignPalette : DesignModel
{
    private string _background = "#0A0A0C";
    private string _backgroundSecondary = "#17171B";
    private double _gradientAngle = 45;
    private string _text = "#F5F5F7";
    private string _secondaryText = "#A8A8B0";
    private string _accent = "#FFFFFF";
    private string _lyricActive = "#FFFFFF";
    private string _lyricInactive = "#66FFFFFF";
    private bool _autoContrast = true;
    private bool _coverFusion = true;

    public string BackgroundColor { get => _background; set => Set(ref _background, value); }
    public string BackgroundSecondaryColor { get => _backgroundSecondary; set => Set(ref _backgroundSecondary, value); }
    public double GradientAngle { get => _gradientAngle; set => Set(ref _gradientAngle, value); }
    public string TextColor { get => _text; set => Set(ref _text, value); }
    public string SecondaryTextColor { get => _secondaryText; set => Set(ref _secondaryText, value); }
    public string AccentColor { get => _accent; set => Set(ref _accent, value); }
    public string LyricActiveColor { get => _lyricActive; set => Set(ref _lyricActive, value); }
    public string LyricInactiveColor { get => _lyricInactive; set => Set(ref _lyricInactive, value); }
    public bool AutoContrast { get => _autoContrast; set => Set(ref _autoContrast, value); }
    public bool CoverFusion { get => _coverFusion; set => Set(ref _coverFusion, value); }
}

public sealed class DesignTypography : DesignModel
{
    private string _fontFamily = "Segoe UI Variable Display";
    private string _fontWeight = "SemiBold";
    private double _titleSize = 26;
    private double _artistSize = 15;
    private double _lyricSize = 29;
    private double _lineHeight = 1.2;

    public string FontFamily { get => _fontFamily; set => Set(ref _fontFamily, value); }
    public string FontWeight { get => _fontWeight; set => Set(ref _fontWeight, value); }
    public double TitleSize { get => _titleSize; set => Set(ref _titleSize, value); }
    public double ArtistSize { get => _artistSize; set => Set(ref _artistSize, value); }
    public double LyricSize { get => _lyricSize; set => Set(ref _lyricSize, value); }
    public double LineHeight { get => _lineHeight; set => Set(ref _lineHeight, value); }
}

public sealed class DesignLyrics : DesignModel
{
    private DesignAlignment _alignment = DesignAlignment.Center;
    private double _widthPercent = 62;
    private double _spacing = 24;
    private double _verticalOffset;
    private double _inactiveOpacity = 0.42;
    private bool _showBackingVocals = true;
    private bool _introDots = true;
    private bool _interludeSeparation = true;

    public DesignAlignment Alignment { get => _alignment; set => Set(ref _alignment, value); }
    public double WidthPercent { get => _widthPercent; set => Set(ref _widthPercent, value); }
    public double Spacing { get => _spacing; set => Set(ref _spacing, value); }
    public double VerticalOffset { get => _verticalOffset; set => Set(ref _verticalOffset, value); }
    public double InactiveOpacity { get => _inactiveOpacity; set => Set(ref _inactiveOpacity, value); }
    public bool ShowBackingVocals { get => _showBackingVocals; set => Set(ref _showBackingVocals, value); }
    public bool IntroDots { get => _introDots; set => Set(ref _introDots, value); }
    public bool InterludeSeparation { get => _interludeSeparation; set => Set(ref _interludeSeparation, value); }
}

public sealed class DesignArtwork : DesignModel
{
    private bool _visible = true;
    private double _sizePercent = 26;
    private double _animatedSizePercent;
    private double _cornerRadius = 18;
    private double _borderThickness;
    private double _shadowOpacity = 0.55;
    private bool _fusion = false;

    public bool Visible { get => _visible; set => Set(ref _visible, value); }

    public double SizePercent
    {
        get => _sizePercent;
        set
        {
            if (!Set(ref _sizePercent, value)) return;
            if (_animatedSizePercent <= 0) RaisePropertyChanged(nameof(AnimatedSizePercent));
        }
    }

    // With no value of its own (0) the animated cover inherits the static size.
    public double AnimatedSizePercent
    {
        get => _animatedSizePercent > 0
            ? Math.Clamp(_animatedSizePercent, 10, 60)
            : Math.Clamp(_sizePercent, 10, 60);
        set
        {
            if (!double.IsFinite(value)) return;
            Set(ref _animatedSizePercent, Math.Clamp(value, 10, 60));
        }
    }

    public double CornerRadius { get => _cornerRadius; set => Set(ref _cornerRadius, value); }
    public double BorderThickness { get => _borderThickness; set => Set(ref _borderThickness, value); }
    public double ShadowOpacity { get => _shadowOpacity; set => Set(ref _shadowOpacity, value); }
    public bool Fusion { get => _fusion; set => Set(ref _fusion, value); }
}

public sealed class DesignBackground : DesignModel
{
    private BackgroundKind _kind = BackgroundKind.CoverBlur;
    private double _blur = 55;
    private double _dim = 0.55;
    private double _coverScale = 1.0;
    private ParticleKind _particles = ParticleKind.None;
    private double _particleIntensity = 0.5;
    private bool _beatReactive = true;
    private bool _animated = true;

    public BackgroundKind Kind { get => _kind; set => Set(ref _kind, value); }
    public double Blur { get => _blur; set => Set(ref _blur, value); }
    public double Dim { get => _dim; set => Set(ref _dim, value); }
    public double CoverScale { get => _coverScale; set => Set(ref _coverScale, value); }
    public ParticleKind Particles { get => _particles; set => Set(ref _particles, value); }
    public double ParticleIntensity { get => _particleIntensity; set => Set(ref _particleIntensity, value); }
    public bool BeatReactive { get => _beatReactive; set => Set(ref _beatReactive, value); }
    /// <summary>The blurred cover moves (big copies drifting and turning, as in Apple Music) instead of standing still.</summary>
    public bool Animated { get => _animated; set => Set(ref _animated, value); }
}

public sealed class DesignAnimations : DesignModel
{
    private LyricAnimation _wordAnimation = LyricAnimation.Fade;
    private int _wordDurationMs = 110;
    private double _wordIntensity = 0.65;
    private VerseTransition _verseTransition = VerseTransition.Fade;
    private int _transitionDurationMs = 300;
    private CoverAnimation _coverAnimation = CoverAnimation.None;
    private double _coverIntensity = 0.5;
    private EasingKind _easing = EasingKind.EaseOut;

    public LyricAnimation WordAnimation { get => _wordAnimation; set => Set(ref _wordAnimation, value); }
    public int WordDurationMs { get => _wordDurationMs; set => Set(ref _wordDurationMs, value); }
    public double WordIntensity { get => _wordIntensity; set => Set(ref _wordIntensity, value); }
    public VerseTransition VerseTransition { get => _verseTransition; set => Set(ref _verseTransition, value); }
    public int TransitionDurationMs { get => _transitionDurationMs; set => Set(ref _transitionDurationMs, value); }
    public CoverAnimation CoverAnimation { get => _coverAnimation; set => Set(ref _coverAnimation, value); }
    public double CoverIntensity { get => _coverIntensity; set => Set(ref _coverIntensity, value); }
    public EasingKind Easing { get => _easing; set => Set(ref _easing, value); }
}

public sealed class DesignControls : DesignModel
{
    private bool _showTransport = true;
    private bool _showProgress = true;
    private bool _showMetadata = true;
    private bool _showTitle = true;
    private double _cornerRadius = 999;
    private ChromeStyle _chromeStyle = ChromeStyle.Rounded;

    public bool ShowTransport { get => _showTransport; set => Set(ref _showTransport, value); }
    public bool ShowProgress { get => _showProgress; set => Set(ref _showProgress, value); }
    public bool ShowMetadata { get => _showMetadata; set => Set(ref _showMetadata, value); }
    public bool ShowTitle { get => _showTitle; set => Set(ref _showTitle, value); }
    public double CornerRadius { get => _cornerRadius; set => Set(ref _cornerRadius, value); }
    public ChromeStyle ChromeStyle { get => _chromeStyle; set => Set(ref _chromeStyle, value); }
}

/// <summary>
/// Desktop "Visualizer" mode: a separate full-screen look made of only three
/// parts (the user's own background, the song credits and the lyrics). It does
/// not touch the regular design settings above. The background file itself
/// lives in the app's visualizer media folder and travels inside .glow packages.
/// </summary>
public sealed class DesignVisualizer : DesignModel
{
    private bool _enabled;
    private VisualizerBackgroundKind _backgroundKind = VisualizerBackgroundKind.Color;
    private string _backgroundColor = "#101018";
    private string _backgroundFile = "";
    private double _backgroundDim = 0.3;
    private bool _showCredits = true;
    private double _creditsSize = 22;
    private VisualizerCreditsAnimation _creditsAnimation = VisualizerCreditsAnimation.Letters;
    private double _lyricsX = 0.5;
    private double _lyricsY = 0.55;
    private double _lyricsWidthPercent = 64;
    private double _lyricsScale = 1.0;
    private string _lyricsFont = "";
    private VisualizerVerseTransition _verseTransition = VisualizerVerseTransition.Rise;
    private VisualizerLyricsColorMode _lyricsColorMode = VisualizerLyricsColorMode.Auto;
    private string _lyricsColor = "#FFFFFF";
    private bool _lyricsBackdrop = true;
    private VisualizerBackgroundFit _backgroundFit = VisualizerBackgroundFit.Cover;
    private double _backgroundZoom = 1;
    private double _backgroundFocusX = 0.5;
    private double _backgroundFocusY = 0.5;
    private double _backgroundBlur;
    private double _backgroundVignette;
    private double _backgroundSpeed = 1;
    private bool _backgroundBlurredBars = true;
    private string _lyricsFontFile = "";
    private string _lyricsWeight = "SemiBold";
    private VisualizerTextAlign _lyricsAlign = VisualizerTextAlign.Center;
    private VisualizerTextCase _lyricsCase = VisualizerTextCase.Normal;
    private double _lyricsHeightPercent = 48;
    private double _lyricsLineHeight = 1.2;
    private double _lyricsSpacing = 24;
    private double _lyricsInactiveOpacity = 0.42;
    private string _lyricsHighlightColor = "";
    private double _lyricsShadow = 0.6;
    private double _veilOpacity = 0.55;
    private double _veilWidth = 1;
    private double _veilHeight = 1;
    private double _veilSoftness = 0.6;
    private string _veilColor = "";
    private double _creditsX = 0.035;
    private double _creditsY = 0.05;
    private VisualizerTextAlign _creditsAlign = VisualizerTextAlign.Left;
    private string _creditsFormat = DefaultCreditsFormat;
    private string _creditsColor = "";
    private double _creditsSpeed = 1;
    private VisualizerTextCase _creditsCase = VisualizerTextCase.Normal;
    private double _lyricsOrder;
    private double _creditsOrder = 1;
    // Lyric studio (see LyricsStudioLimits for the ranges).
    private double _lyricsDistanceFade = 1;
    private double _lyricsInactiveScale = 0.96;
    private double _lyricsDistanceBlur = 1;
    private bool _lyricsDimUnsung = true;
    private bool _lyricsBleed;
    private bool _lyricsMirrorX;
    private bool _lyricsMirrorY;
    private double _lyricsRotation;
    private double _lyricsSkew;
    private double _lyricsBlur;
    private double _lyricsCondense = 1;
    private bool _lyricsPageMode;
    private int _lyricsPageLines = LyricsStudioLimits.DefaultPageLines;
    private LyricsHighlightStyle _lyricsHighlightStyle = LyricsHighlightStyle.Color;
    private string _lyricsMarkerColor = LyricsStudioLimits.DefaultMarkerColor;
    private double _lyricsMarkerPadding = 0.15;
    private double _lyricsMarkerRadius = 0.35;
    private string _backgroundColor2 = "";
    private double _backgroundGradientAngle = 90;
    private double _backgroundGrain;
    private bool _lyricsReveal;
    private bool _lyricsNoGlide;
    private ReactionSource _backgroundReactSource = ReactionSource.Beat;
    private double _backgroundReactZoom;
    private double _backgroundReactSpeed;
    private double _backgroundReactFlash;
    private double _backgroundReactShake;
    private double _backgroundReactSmooth = BackgroundReaction.Smooth.Default;

    /// <summary>
    /// Everything placed on the visualizer besides the lyrics and the credits: the cover,
    /// pictures, text, shapes and audio spectrums, each with its own reactions to the music.
    /// </summary>
    public List<SceneLayer> Layers { get; set; } = new();

    /// <summary>The 3D stage: solid letters and shapes with their own camera and light. Empty costs nothing.</summary>
    public Stage3D Stage { get; set; } = new();

    /// <summary>Where the lyrics sit in the stacking order of the scene (higher is in front).</summary>
    public double LyricsOrder { get => _lyricsOrder; set => Set(ref _lyricsOrder, value); }

    /// <summary>Where the song credits sit in the stacking order of the scene.</summary>
    public double CreditsOrder { get => _creditsOrder; set => Set(ref _creditsOrder, value); }

    /// <summary>Credits template: {title}, {artist} and {album} are replaced; "\n" starts a new line.</summary>
    public const string DefaultCreditsFormat = "{title} - {artist} - {album}";

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public VisualizerBackgroundKind BackgroundKind { get => _backgroundKind; set => Set(ref _backgroundKind, value); }
    public string BackgroundColor { get => _backgroundColor; set => Set(ref _backgroundColor, value); }

    /// <summary>File name (no folders) inside the visualizer media folder; empty for a solid color.</summary>
    public string BackgroundFile { get => _backgroundFile; set => Set(ref _backgroundFile, value); }

    public double BackgroundDim { get => _backgroundDim; set => Set(ref _backgroundDim, value); }
    public bool ShowCredits { get => _showCredits; set => Set(ref _showCredits, value); }
    public double CreditsSize { get => _creditsSize; set => Set(ref _creditsSize, value); }

    /// <summary>How the credits come and go: a plain fade, letter by letter in random order, or letter by letter on a loop.</summary>
    public VisualizerCreditsAnimation CreditsAnimation { get => _creditsAnimation; set => Set(ref _creditsAnimation, value); }

    /// <summary>Center of the lyrics block as a fraction of the window width (0..1).</summary>
    public double LyricsX { get => _lyricsX; set => Set(ref _lyricsX, value); }

    /// <summary>Center of the lyrics block as a fraction of the window height (0..1).</summary>
    public double LyricsY { get => _lyricsY; set => Set(ref _lyricsY, value); }

    public double LyricsWidthPercent { get => _lyricsWidthPercent; set => Set(ref _lyricsWidthPercent, value); }
    public double LyricsScale { get => _lyricsScale; set => Set(ref _lyricsScale, value); }

    /// <summary>Font for the lyrics and credits in the visualizer; empty uses the design's font.</summary>
    public string LyricsFont { get => _lyricsFont; set => Set(ref _lyricsFont, value ?? ""); }

    /// <summary>Animation from one verse to the next while the visualizer is on.</summary>
    public VisualizerVerseTransition VerseTransition { get => _verseTransition; set => Set(ref _verseTransition, value); }

    /// <summary>Text color of the lyrics and credits. Auto picks white or dark from the background behind them.</summary>
    public VisualizerLyricsColorMode LyricsColorMode { get => _lyricsColorMode; set => Set(ref _lyricsColorMode, value); }

    /// <summary>The user's own text color, used when <see cref="LyricsColorMode"/> is Custom.</summary>
    public string LyricsColor { get => _lyricsColor; set => Set(ref _lyricsColor, value ?? "#FFFFFF"); }

    /// <summary>A soft veil and shadow behind the lyrics so they read on any background.</summary>
    public bool LyricsBackdrop { get => _lyricsBackdrop; set => Set(ref _lyricsBackdrop, value); }

    public VisualizerBackgroundFit BackgroundFit { get => _backgroundFit; set => Set(ref _backgroundFit, value); }

    /// <summary>Extra zoom over the fit (1 = none, up to 3).</summary>
    public double BackgroundZoom { get => _backgroundZoom; set => Set(ref _backgroundZoom, value); }

    /// <summary>Which part of the background stays in view (0 = left/top, 0.5 = center, 1 = right/bottom).</summary>
    public double BackgroundFocusX { get => _backgroundFocusX; set => Set(ref _backgroundFocusX, value); }
    public double BackgroundFocusY { get => _backgroundFocusY; set => Set(ref _backgroundFocusY, value); }

    public double BackgroundBlur { get => _backgroundBlur; set => Set(ref _backgroundBlur, value); }
    public double BackgroundVignette { get => _backgroundVignette; set => Set(ref _backgroundVignette, value); }

    /// <summary>Playback speed of a GIF or video background.</summary>
    public double BackgroundSpeed { get => _backgroundSpeed; set => Set(ref _backgroundSpeed, value); }

    /// <summary>Fills the empty sides of a fitted picture with a blurred copy of it instead of the solid color.</summary>
    public bool BackgroundBlurredBars { get => _backgroundBlurredBars; set => Set(ref _backgroundBlurredBars, value); }

    /// <summary>The user's own font file (bare name in the media folder); <see cref="LyricsFont"/> then holds its family name.</summary>
    public string LyricsFontFile { get => _lyricsFontFile; set => Set(ref _lyricsFontFile, value ?? ""); }

    public string LyricsWeight { get => _lyricsWeight; set => Set(ref _lyricsWeight, value ?? "SemiBold"); }
    public VisualizerTextAlign LyricsAlign { get => _lyricsAlign; set => Set(ref _lyricsAlign, value); }
    public VisualizerTextCase LyricsCase { get => _lyricsCase; set => Set(ref _lyricsCase, value); }

    /// <summary>Height of the lyrics area as a percent of the window height.</summary>
    public double LyricsHeightPercent { get => _lyricsHeightPercent; set => Set(ref _lyricsHeightPercent, value); }

    /// <summary>Line height as a multiple of the font size.</summary>
    public double LyricsLineHeight { get => _lyricsLineHeight; set => Set(ref _lyricsLineHeight, value); }

    /// <summary>Space between verses, in pixels at full-screen size.</summary>
    public double LyricsSpacing { get => _lyricsSpacing; set => Set(ref _lyricsSpacing, value); }

    public double LyricsInactiveOpacity { get => _lyricsInactiveOpacity; set => Set(ref _lyricsInactiveOpacity, value); }

    /// <summary>Color of the words already sung; "" uses the text color.</summary>
    public string LyricsHighlightColor { get => _lyricsHighlightColor; set => Set(ref _lyricsHighlightColor, value ?? ""); }

    /// <summary>Strength of the soft shadow under the lyrics (0 = none).</summary>
    public double LyricsShadow { get => _lyricsShadow; set => Set(ref _lyricsShadow, value); }

    public double VeilOpacity { get => _veilOpacity; set => Set(ref _veilOpacity, value); }

    /// <summary>How far the veil reaches past the sides of the text (multiplier).</summary>
    public double VeilWidth { get => _veilWidth; set => Set(ref _veilWidth, value); }

    /// <summary>How far the veil reaches above and below the text (multiplier).</summary>
    public double VeilHeight { get => _veilHeight; set => Set(ref _veilHeight, value); }

    public double VeilSoftness { get => _veilSoftness; set => Set(ref _veilSoftness, value); }

    /// <summary>Veil color; "" takes the opposite tone of the text.</summary>
    public string VeilColor { get => _veilColor; set => Set(ref _veilColor, value ?? ""); }

    /// <summary>Credits anchor as a fraction of the window (its left, center or right edge, by <see cref="CreditsAlign"/>).</summary>
    public double CreditsX { get => _creditsX; set => Set(ref _creditsX, value); }

    /// <summary>Top of the credits as a fraction of the window height.</summary>
    public double CreditsY { get => _creditsY; set => Set(ref _creditsY, value); }

    public VisualizerTextAlign CreditsAlign { get => _creditsAlign; set => Set(ref _creditsAlign, value); }
    public string CreditsFormat { get => _creditsFormat; set => Set(ref _creditsFormat, value ?? DefaultCreditsFormat); }

    /// <summary>Credits text color; "" follows the lyrics color.</summary>
    public string CreditsColor { get => _creditsColor; set => Set(ref _creditsColor, value ?? ""); }

    public double CreditsSpeed { get => _creditsSpeed; set => Set(ref _creditsSpeed, value); }
    public VisualizerTextCase CreditsCase { get => _creditsCase; set => Set(ref _creditsCase, value); }

    /// <summary>How much lines fade with their distance from the middle of the box: 0 keeps every line as clear as the rest.</summary>
    public double LyricsDistanceFade { get => _lyricsDistanceFade; set => Set(ref _lyricsDistanceFade, value); }
    /// <summary>Size of the lines that are not being sung, next to the current one (1 = same size).</summary>
    public double LyricsInactiveScale { get => _lyricsInactiveScale; set => Set(ref _lyricsInactiveScale, value); }
    /// <summary>How out of focus lines get with their distance from the current one (0 = sharp, 1 = the default).</summary>
    public double LyricsDistanceBlur { get => _lyricsDistanceBlur; set => Set(ref _lyricsDistanceBlur, value); }
    /// <summary>Whether the words of the current line not sung yet are dimmed.</summary>
    public bool LyricsDimUnsung { get => _lyricsDimUnsung; set => Set(ref _lyricsDimUnsung, value); }
    /// <summary>The lyrics box may run past the window edges and loses its inner margin.</summary>
    public bool LyricsBleed { get => _lyricsBleed; set => Set(ref _lyricsBleed, value); }
    public bool LyricsMirrorX { get => _lyricsMirrorX; set => Set(ref _lyricsMirrorX, value); }
    public bool LyricsMirrorY { get => _lyricsMirrorY; set => Set(ref _lyricsMirrorY, value); }
    /// <summary>Rotation of the whole lyrics block, in degrees.</summary>
    public double LyricsRotation { get => _lyricsRotation; set => Set(ref _lyricsRotation, value); }
    /// <summary>Horizontal slant of the whole lyrics block, in degrees.</summary>
    public double LyricsSkew { get => _lyricsSkew; set => Set(ref _lyricsSkew, value); }
    /// <summary>Blur of the whole lyrics block, in pixels at 1080p.</summary>
    public double LyricsBlur { get => _lyricsBlur; set => Set(ref _lyricsBlur, value); }
    /// <summary>Horizontal scale of the letters: below 1 narrows (condensed type), above 1 widens.</summary>
    public double LyricsCondense { get => _lyricsCondense; set => Set(ref _lyricsCondense, value); }
    /// <summary>Shows a whole page of lines that holds still instead of a list that scrolls with the song.</summary>
    public bool LyricsPageMode { get => _lyricsPageMode; set => Set(ref _lyricsPageMode, value); }
    public int LyricsPageLines { get => _lyricsPageLines; set => Set(ref _lyricsPageLines, value); }
    public LyricsHighlightStyle LyricsHighlightStyle { get => _lyricsHighlightStyle; set => Set(ref _lyricsHighlightStyle, value); }
    public string LyricsMarkerColor { get => _lyricsMarkerColor; set => Set(ref _lyricsMarkerColor, value ?? LyricsStudioLimits.DefaultMarkerColor); }
    /// <summary>Room around the words inside the highlighter mark, as a share of the text size.</summary>
    public double LyricsMarkerPadding { get => _lyricsMarkerPadding; set => Set(ref _lyricsMarkerPadding, value); }
    /// <summary>Roundness of the highlighter mark (0 square, 1 pill).</summary>
    public double LyricsMarkerRadius { get => _lyricsMarkerRadius; set => Set(ref _lyricsMarkerRadius, value); }
    /// <summary>"" for a flat background color, otherwise the second color of a gradient.</summary>
    public string BackgroundColor2 { get => _backgroundColor2; set => Set(ref _backgroundColor2, value ?? ""); }
    public double BackgroundGradientAngle { get => _backgroundGradientAngle; set => Set(ref _backgroundGradientAngle, value); }
    /// <summary>Strength of a still film grain over the background (0 = none).</summary>
    public double BackgroundGrain { get => _backgroundGrain; set => Set(ref _backgroundGrain, value); }
    /// <summary>Words show up in place only as they are sung, and the lines still to come stay hidden.</summary>
    public bool LyricsReveal { get => _lyricsReveal; set => Set(ref _lyricsReveal, value); }
    /// <summary>The lines jump straight to the next verse: no glide, no easing, no verse transition at all.</summary>
    public bool LyricsNoGlide { get => _lyricsNoGlide; set => Set(ref _lyricsNoGlide, value); }
    /// <summary>What part of the music moves the background (see <see cref="BackgroundReaction"/>).</summary>
    public ReactionSource BackgroundReactSource { get => _backgroundReactSource; set => Set(ref _backgroundReactSource, value); }
    /// <summary>How much the background zooms in with the music (0 = none).</summary>
    public double BackgroundReactZoom { get => _backgroundReactZoom; set => Set(ref _backgroundReactZoom, value); }
    /// <summary>How much faster a video or GIF background plays with the music (1 = up to twice as fast).</summary>
    public double BackgroundReactSpeed { get => _backgroundReactSpeed; set => Set(ref _backgroundReactSpeed, value); }
    /// <summary>How bright the background flashes with the music.</summary>
    public double BackgroundReactFlash { get => _backgroundReactFlash; set => Set(ref _backgroundReactFlash, value); }
    /// <summary>How much the background shakes with the music.</summary>
    public double BackgroundReactShake { get => _backgroundReactShake; set => Set(ref _backgroundReactShake, value); }
    /// <summary>How slowly the background settles after a hit (0 snappy, 1 slow).</summary>
    public double BackgroundReactSmooth { get => _backgroundReactSmooth; set => Set(ref _backgroundReactSmooth, value); }

    /// <summary>Copies every visualizer setting from <paramref name="other"/>.</summary>
    public void CopyFrom(DesignVisualizer other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Enabled = other.Enabled;
        BackgroundKind = other.BackgroundKind;
        BackgroundColor = other.BackgroundColor;
        BackgroundFile = other.BackgroundFile;
        BackgroundDim = other.BackgroundDim;
        ShowCredits = other.ShowCredits;
        CreditsSize = other.CreditsSize;
        CreditsAnimation = other.CreditsAnimation;
        LyricsX = other.LyricsX;
        LyricsY = other.LyricsY;
        LyricsWidthPercent = other.LyricsWidthPercent;
        LyricsScale = other.LyricsScale;
        LyricsFont = other.LyricsFont;
        VerseTransition = other.VerseTransition;
        LyricsColorMode = other.LyricsColorMode;
        LyricsColor = other.LyricsColor;
        LyricsBackdrop = other.LyricsBackdrop;
        BackgroundFit = other.BackgroundFit;
        BackgroundZoom = other.BackgroundZoom;
        BackgroundFocusX = other.BackgroundFocusX;
        BackgroundFocusY = other.BackgroundFocusY;
        BackgroundBlur = other.BackgroundBlur;
        BackgroundVignette = other.BackgroundVignette;
        BackgroundSpeed = other.BackgroundSpeed;
        BackgroundBlurredBars = other.BackgroundBlurredBars;
        LyricsFontFile = other.LyricsFontFile;
        LyricsWeight = other.LyricsWeight;
        LyricsAlign = other.LyricsAlign;
        LyricsCase = other.LyricsCase;
        LyricsHeightPercent = other.LyricsHeightPercent;
        LyricsLineHeight = other.LyricsLineHeight;
        LyricsSpacing = other.LyricsSpacing;
        LyricsInactiveOpacity = other.LyricsInactiveOpacity;
        LyricsHighlightColor = other.LyricsHighlightColor;
        LyricsShadow = other.LyricsShadow;
        VeilOpacity = other.VeilOpacity;
        VeilWidth = other.VeilWidth;
        VeilHeight = other.VeilHeight;
        VeilSoftness = other.VeilSoftness;
        VeilColor = other.VeilColor;
        CreditsX = other.CreditsX;
        CreditsY = other.CreditsY;
        CreditsAlign = other.CreditsAlign;
        CreditsFormat = other.CreditsFormat;
        CreditsColor = other.CreditsColor;
        CreditsSpeed = other.CreditsSpeed;
        CreditsCase = other.CreditsCase;
        LyricsOrder = other.LyricsOrder;
        CreditsOrder = other.CreditsOrder;
        LyricsDistanceFade = other.LyricsDistanceFade;
        LyricsInactiveScale = other.LyricsInactiveScale;
        LyricsDistanceBlur = other.LyricsDistanceBlur;
        LyricsDimUnsung = other.LyricsDimUnsung;
        LyricsBleed = other.LyricsBleed;
        LyricsMirrorX = other.LyricsMirrorX;
        LyricsMirrorY = other.LyricsMirrorY;
        LyricsRotation = other.LyricsRotation;
        LyricsSkew = other.LyricsSkew;
        LyricsBlur = other.LyricsBlur;
        LyricsCondense = other.LyricsCondense;
        LyricsPageMode = other.LyricsPageMode;
        LyricsPageLines = other.LyricsPageLines;
        LyricsHighlightStyle = other.LyricsHighlightStyle;
        LyricsMarkerColor = other.LyricsMarkerColor;
        LyricsMarkerPadding = other.LyricsMarkerPadding;
        LyricsMarkerRadius = other.LyricsMarkerRadius;
        BackgroundColor2 = other.BackgroundColor2;
        BackgroundGradientAngle = other.BackgroundGradientAngle;
        BackgroundGrain = other.BackgroundGrain;
        LyricsReveal = other.LyricsReveal;
        LyricsNoGlide = other.LyricsNoGlide;
        BackgroundReactSource = other.BackgroundReactSource;
        BackgroundReactZoom = other.BackgroundReactZoom;
        BackgroundReactSpeed = other.BackgroundReactSpeed;
        BackgroundReactFlash = other.BackgroundReactFlash;
        BackgroundReactShake = other.BackgroundReactShake;
        BackgroundReactSmooth = other.BackgroundReactSmooth;
        Layers = other.Layers.Select(l => l.Clone()).ToList();
        Stage = other.Stage.Clone();
    }
}
