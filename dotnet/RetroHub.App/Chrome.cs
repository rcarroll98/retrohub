using System.Runtime.InteropServices;

#if MACCATALYST
using UIKit;
#endif

namespace RetroHub.App;

// One scale for console chrome. A 1080p-class point canvas keeps today's sizes.
// A 4K-class panel running near 1× (points ≈ pixels, as on this Mac's 3840×2160
// desktop) uses one fixed step, so text, buttons, covers, and spacing stay a
// desk-console size. Dragging the window does not retune it, and a higher pixel
// count does not shrink it. The game picture is not scaled here.
static class Chrome
{
    public static double Scale { get; private set; } = 1;
    public static double AppKitWidth { get; private set; }
    public static double AppKitHeight { get; private set; }
    public static double UiKitWidth { get; private set; }
    public static double UiKitHeight { get; private set; }
    public static double BackingScale { get; private set; } = 1;
    public static double UiKitToAppKit { get; private set; } = 1;

    static bool _ready;
    static bool _installed;

    public static void Configure()
    {
        if (_ready)
            return;
        try
        {
#if MACCATALYST
            ReadMac();
#else
            ReadOther();
#endif
        }
        catch (Exception)
        {
            return;
        }
        if (AppKitWidth < 320 && UiKitWidth < 320)
            return;
        Scale = ScaleFor(AppKitWidth, AppKitHeight, BackingScale, UiKitToAppKit);
        _ready = true;
        Console.WriteLine(
            $"RetroHub chrome scale {Scale:0.00} appkit {AppKitWidth:0}x{AppKitHeight:0} backing {BackingScale:0.00} uikit {UiKitWidth:0}x{UiKitHeight:0} uikit-to-appkit {UiKitToAppKit:0.00}");
    }

    public static void Install(Application app)
    {
        Configure();
        if (_installed)
            return;
        _installed = true;
        app.Resources.Add(LabelStyle());
        app.Resources.Add(ButtonStyle());
        app.Resources.Add(EntryStyle());
        StyleSystemChrome();
    }

    // Layout points used by MAUI (UIKit points on Mac Catalyst).
    public static double Dp(double design)
    {
        if (design <= 0 || Scale == 1)
            return design;
        return Math.Round(design * Scale, 1, MidpointRounding.AwayFromZero);
    }

    // AppKit points for the fullscreen Back chip. Same step as Dp, without
    // applying the Catalyst UIKit-to-AppKit factor a second time.
    public static double AppKit(double design) => Dp(design);

    public static Thickness Thick(double all) => new(Dp(all));

    public static Thickness Thick(double horizontal, double vertical) => new(Dp(horizontal), Dp(vertical));

    public static Thickness Thick(double left, double top, double right, double bottom) =>
        new(Dp(left), Dp(top), Dp(right), Dp(bottom));

    public static Button Size(Button button)
    {
        button.FontSize = Dp(17);
        button.Padding = Thick(18, 12);
        button.MinimumHeightRequest = Dp(44);
        button.MinimumWidthRequest = Dp(88);
        return button;
    }

    public static Button Plain(Button button)
    {
        Size(button);
        button.BackgroundColor = Palette.Background;
        button.TextColor = Palette.Text;
        button.BorderColor = Palette.Line;
        button.BorderWidth = Math.Max(1, Dp(1));
        button.CornerRadius = 0;
        button.HorizontalOptions = LayoutOptions.Start;
        return button;
    }

    public static Button Primary(Button button)
    {
        Plain(button);
        button.TextColor = Palette.Accent;
        button.BorderColor = Palette.Accent;
        return button;
    }

    public static Entry Input(string placeholder) => new()
    {
        Placeholder = placeholder,
        TextColor = Palette.Text,
        PlaceholderColor = Palette.Muted,
        BackgroundColor = Colors.Transparent
    };

    public static Border Field(View content) => new()
    {
        Stroke = new SolidColorBrush(Palette.Line),
        StrokeThickness = Math.Max(1, Dp(1)),
        BackgroundColor = Palette.Background,
        Padding = Thick(8, 2),
        StrokeShape = new Microsoft.Maui.Controls.Shapes.Rectangle(),
        HorizontalOptions = LayoutOptions.Fill,
        Content = content
    };

    public static BoxView Rule() => new()
    {
        HeightRequest = Math.Max(1, Dp(1)),
        Color = Palette.Line,
        HorizontalOptions = LayoutOptions.Fill
    };

    public static double Fit(double desired, double screen)
    {
        if (screen < 400)
            return desired;
        var limit = screen * 0.92;
        return desired < limit ? desired : Math.Round(limit);
    }

    // Coarse display classes, not a continuous function of the pixel size.
    // 4K 1× (long edge ≥ 3000 points and backing ≤ 1.25) → one step of about 2.
    // That keeps body text at least ~20pt and a wide cover at least ~200pt
    // after the ~0.77 Catalyst map. HiDPI 1080p-class canvases stay at 1.
    internal static double ScaleFor(double width, double height, double backing, double uikitToAppKit)
    {
        var longEdge = Math.Max(width, height);
        var pixelsPerPoint = backing <= 0 ? 1 : backing;
        var fourKAtOneX = longEdge >= 3000 && pixelsPerPoint <= 1.25;
        if (!fourKAtOneX)
            return 1;
        var ratio = uikitToAppKit;
        if (ratio < 0.4 || ratio > 1.05)
            ratio = 0.77;
        var scale = 2.0;
        if (14 * scale * ratio < 20)
            scale = 20 / (14 * ratio);
        if (176 * scale * ratio < 200)
            scale = Math.Max(scale, 200 / (176 * ratio));
        var stepped = Math.Ceiling((scale - 1e-9) * 4) / 4.0;
        if (stepped < 2)
            stepped = 2;
        if (stepped > 3)
            stepped = 3;
        return stepped;
    }

    static Style LabelStyle()
    {
        var style = new Style(typeof(Label));
        style.Setters.Add(new Setter { Property = Label.FontSizeProperty, Value = Dp(15) });
        style.Setters.Add(new Setter { Property = Label.TextColorProperty, Value = Palette.Text });
        style.Setters.Add(new Setter { Property = Label.HorizontalTextAlignmentProperty, Value = TextAlignment.Start });
        return style;
    }

    static Style ButtonStyle()
    {
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter { Property = Button.FontSizeProperty, Value = Dp(17) });
        style.Setters.Add(new Setter { Property = Button.PaddingProperty, Value = Thick(18, 12) });
        style.Setters.Add(new Setter { Property = Button.TextColorProperty, Value = Palette.Text });
        style.Setters.Add(new Setter { Property = Button.BorderColorProperty, Value = Palette.Line });
        style.Setters.Add(new Setter { Property = Button.BorderWidthProperty, Value = Math.Max(1, Dp(1)) });
        style.Setters.Add(new Setter { Property = Button.CornerRadiusProperty, Value = 0 });
        style.Setters.Add(new Setter { Property = VisualElement.BackgroundColorProperty, Value = Palette.Background });
        style.Setters.Add(new Setter { Property = VisualElement.MinimumHeightRequestProperty, Value = Dp(48) });
        style.Setters.Add(new Setter { Property = VisualElement.MinimumWidthRequestProperty, Value = Dp(88) });
        return style;
    }

    static Style EntryStyle()
    {
        var style = new Style(typeof(Entry));
        style.Setters.Add(new Setter { Property = Entry.FontSizeProperty, Value = Dp(16) });
        style.Setters.Add(new Setter { Property = Entry.TextColorProperty, Value = Palette.Text });
        style.Setters.Add(new Setter { Property = Entry.PlaceholderColorProperty, Value = Palette.Muted });
        style.Setters.Add(new Setter { Property = VisualElement.BackgroundColorProperty, Value = Colors.Transparent });
        style.Setters.Add(new Setter { Property = VisualElement.MinimumHeightRequestProperty, Value = Dp(44) });
        return style;
    }

    static void StyleSystemChrome()
    {
#if MACCATALYST
        try
        {
            var text = Ui(Palette.Text);
            var title = new UIStringAttributes
            {
                Font = UIFont.SystemFontOfSize((NFloat)Dp(17), UIFontWeight.Regular),
                ForegroundColor = text
            };
            var appearance = new UINavigationBarAppearance();
            appearance.ConfigureWithOpaqueBackground();
            appearance.BackgroundColor = Ui(Palette.Background);
            appearance.ShadowColor = Ui(Palette.Line);
            appearance.TitleTextAttributes = title;
            UINavigationBar.Appearance.StandardAppearance = appearance;
            UINavigationBar.Appearance.ScrollEdgeAppearance = appearance;
            UINavigationBar.Appearance.CompactAppearance = appearance;
            UINavigationBar.Appearance.TitleTextAttributes = title;
            var bar = new UIStringAttributes
            {
                Font = UIFont.SystemFontOfSize((NFloat)Dp(17), UIFontWeight.Regular),
                ForegroundColor = text
            };
            UIBarButtonItem.Appearance.SetTitleTextAttributes(bar, UIControlState.Normal);
            UIBarButtonItem.Appearance.SetTitleTextAttributes(bar, UIControlState.Highlighted);
            UINavigationBar.Appearance.TintColor = text;
            var config = UIImageSymbolConfiguration.Create((NFloat)Dp(18), UIImageSymbolWeight.Regular);
            var image = UIImage.GetSystemImage("chevron.backward", config);
            if (image is not null)
            {
                UINavigationBar.Appearance.BackIndicatorImage = image;
                UINavigationBar.Appearance.BackIndicatorTransitionMaskImage = image;
            }
        }
        catch (Exception)
        {
        }
#endif
    }

#if MACCATALYST
    static UIColor Ui(Color color) =>
        UIColor.FromRGB((NFloat)color.Red, (NFloat)color.Green, (NFloat)color.Blue);

    const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [DllImport(CoreGraphics)]
    static extern uint CGMainDisplayID();

    [DllImport(CoreGraphics)]
    static extern IntPtr CGDisplayCopyDisplayMode(uint display);

    [DllImport(CoreGraphics)]
    static extern nuint CGDisplayModeGetWidth(IntPtr mode);

    [DllImport(CoreGraphics)]
    static extern nuint CGDisplayModeGetHeight(IntPtr mode);

    [DllImport(CoreGraphics)]
    static extern nuint CGDisplayModeGetPixelWidth(IntPtr mode);

    [DllImport(CoreGraphics)]
    static extern nuint CGDisplayModeGetPixelHeight(IntPtr mode);

    [DllImport(CoreGraphics)]
    static extern void CGDisplayModeRelease(IntPtr mode);

    static void ReadMac()
    {
        double appW = 0, appH = 0, pixelsW = 0, pixelsH = 0;
        try
        {
            var mode = CGDisplayCopyDisplayMode(CGMainDisplayID());
            if (mode != IntPtr.Zero)
            {
                appW = (double)CGDisplayModeGetWidth(mode);
                appH = (double)CGDisplayModeGetHeight(mode);
                pixelsW = (double)CGDisplayModeGetPixelWidth(mode);
                pixelsH = (double)CGDisplayModeGetPixelHeight(mode);
                CGDisplayModeRelease(mode);
            }
        }
        catch (Exception)
        {
        }
        double uiW = 0, uiH = 0;
        try
        {
            var bounds = UIScreen.MainScreen.Bounds;
            uiW = bounds.Width;
            uiH = bounds.Height;
        }
        catch (Exception)
        {
        }
        if (appW < 320 || appH < 240)
        {
            appW = uiW;
            appH = uiH;
            try
            {
                var native = UIScreen.MainScreen.NativeBounds;
                pixelsW = native.Width;
                pixelsH = native.Height;
            }
            catch (Exception)
            {
            }
        }
        AppKitWidth = appW;
        AppKitHeight = appH;
        UiKitWidth = uiW;
        UiKitHeight = uiH;
        var pointLong = Math.Max(appW, appH);
        var pixelLong = Math.Max(pixelsW, pixelsH);
        BackingScale = pointLong > 1 && pixelLong > 1 ? pixelLong / pointLong : 1;
        var ratio = appW > 1 && uiW > 1 ? appW / uiW : 1;
        UiKitToAppKit = ratio is >= 0.4 and <= 1.05 ? ratio : 0.77;
    }
#else
    static void ReadOther()
    {
        var info = DeviceDisplay.MainDisplayInfo;
        var density = info.Density <= 0 ? 1 : info.Density;
        AppKitWidth = info.Width / density;
        AppKitHeight = info.Height / density;
        UiKitWidth = AppKitWidth;
        UiKitHeight = AppKitHeight;
        BackingScale = density;
        UiKitToAppKit = 1;
    }
#endif
}
