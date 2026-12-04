using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;

namespace RetroHub.App;

sealed class ConsoleFocusHost : Layout, IConsoleFocus
{
    readonly ContentView _body = new() { ZIndex = 1 };
    readonly Border _mark = new()
    {
        InputTransparent = true,
        BackgroundColor = Colors.Transparent,
        Stroke = new SolidColorBrush(Palette.Accent),
        StrokeThickness = 0,
        Padding = 0,
        StrokeShape = new Rectangle(),
        ZIndex = 2
    };

    readonly List<(Label Label, Color? Color)> _text = new();

    public double Inset { get; set; } = Chrome.Dp(7);

    public bool FillOnFocus { get; set; }

    public Func<Task>? OnActivate { get; set; }
    public Action<bool>? FocusChanged { get; set; }
    bool _focused;
    bool _hovered;
    public bool LiftOnFocus { get; set; }

    public bool PrefersInitialFocus { get; set; }

    public VisualElement FocusElement => this;

    public View? Child
    {
        get => _body.Content;
        set
        {
            _body.Content = value;
            InvalidateMeasure();
        }
    }

    public ConsoleFocusHost()
    {
        BackgroundColor = Colors.Transparent;
        HorizontalOptions = LayoutOptions.Start;
        VerticalOptions = LayoutOptions.Start;
        Children.Add(_mark);
        Children.Add(_body);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await RunAsync();
        _body.GestureRecognizers.Add(tap);
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => { _hovered = true; AnimateLift(); };
        pointer.PointerExited += (_, _) => { _hovered = false; AnimateLift(); };
        GestureRecognizers.Add(pointer);
        Unloaded += (_, _) =>
        {
            this.AbortAnimation("CardLift");
            _hovered = false;
            TranslationY = RotationX = RotationY = Rotation = 0;
            Scale = 1;
        };
    }

    public void SetControllerFocus(bool focused)
    {
        if (_focused != focused) { _focused = focused; FocusChanged?.Invoke(focused); AnimateLift(); }
        // Covers have no inset and paint their entire bounds. Their focus ring
        // must sit above the artwork; filled text buttons keep the mark behind.
        _mark.ZIndex = FillOnFocus ? 0 : 2;
        var line = focused && !FillOnFocus ? Math.Max(2, Chrome.Dp(2)) : Math.Max(1, Chrome.Dp(1));
        _mark.StrokeThickness = focused || FillOnFocus ? line : 0;
        _mark.BackgroundColor = focused && FillOnFocus ? Palette.Accent : Colors.Transparent;
        if (!FillOnFocus)
            return;
        if (focused)
        {
            if (_text.Count > 0)
                return;
            foreach (var label in Labels(_body.Content))
            {
                _text.Add((label, label.TextColor));
                label.TextColor = Palette.Background;
            }
            return;
        }
        foreach (var (label, color) in _text)
            label.TextColor = color;
        _text.Clear();
    }

    void AnimateLift()
    {
        if (!LiftOnFocus) return;
        this.AbortAnimation("CardLift");
        bool raised = _focused || _hovered;
        // Changing sibling drawing order reparents Android views and reloads
        // their images. Transforms provide the lift without rebuilding them.
        // Tilt first, then level out: opposite corners rise at different times.
        // Start from the current pose so rapid navigation never snaps the card.
        double y = TranslationY, scale = Scale, rx = RotationX, ry = RotationY, roll = Rotation;
        var motion = new Animation();
        motion.Add(0, 1, new Animation(v => TranslationY = v, y, raised ? -7 : 0, Easing.CubicOut));
        motion.Add(0, 1, new Animation(v => Scale = v, scale, raised ? 1.025 : 1, Easing.CubicOut));
        motion.Add(0, .42, new Animation(v => RotationX = v, rx, raised ? 3 : 0, Easing.SinOut));
        motion.Add(.12, .55, new Animation(v => RotationY = v, ry, raised ? -3 : 0, Easing.SinOut));
        motion.Add(0, .45, new Animation(v => Rotation = v, roll, raised ? -.6 : 0, Easing.SinOut));
        if (raised)
        {
            motion.Add(.42, 1, new Animation(v => RotationX = v, 3, 0, Easing.SinInOut));
            motion.Add(.55, 1, new Animation(v => RotationY = v, -3, 0, Easing.SinInOut));
            motion.Add(.45, 1, new Animation(v => Rotation = v, -.6, 0, Easing.SinInOut));
        }
        motion.Commit(this, "CardLift", length: raised ? 300u : 180u);
    }

    static IEnumerable<Label> Labels(View? view)
    {
        if (view is null)
            yield break;
        if (view is Label label)
            yield return label;
        if (view is Layout layout)
        {
            foreach (var child in layout.Children)
            {
                if (child is View item)
                {
                    foreach (var nested in Labels(item))
                        yield return nested;
                }
            }
        }
        if (view is IContentView content && content.PresentedContent is View presented)
        {
            foreach (var nested in Labels(presented))
                yield return nested;
        }
    }

    public bool Invoke()
    {
        if (!IsEnabled || OnActivate is null)
            return false;
        _ = RunAsync();
        return true;
    }

    async Task RunAsync()
    {
        if (!IsEnabled || OnActivate is null)
            return;
        await OnActivate();
    }

    protected override ILayoutManager CreateLayoutManager() => new Manager(this);

    sealed class Manager(ConsoleFocusHost host) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var inset = host.Inset;
            var size = host._body.Measure(Shrink(widthConstraint, inset), Shrink(heightConstraint, inset));
            var width = size.Width + inset * 2;
            var height = size.Height + inset * 2;
            host._mark.Measure(width, height);
            return new Size(width, height);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var inset = host.Inset;
            host._mark.Arrange(new Rect(0, 0, bounds.Width, bounds.Height));
            host._body.Arrange(new Rect(inset, inset, Math.Max(0, bounds.Width - inset * 2), Math.Max(0, bounds.Height - inset * 2)));
            return new Size(bounds.Width, bounds.Height);
        }

        static double Shrink(double constraint, double inset) =>
            double.IsInfinity(constraint) ? double.PositiveInfinity : Math.Max(0, constraint - inset * 2);
    }
}
