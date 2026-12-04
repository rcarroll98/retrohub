namespace RetroHub.App;

public class ConsolesPage : ContentPage
{
    readonly AppState _state;
    readonly List<PathLine> _paths = new();
    readonly Label _status = new() { TextColor = Palette.Muted, HorizontalTextAlignment = TextAlignment.Start };

    public ConsolesPage(AppState state)
    {
        _state = state;
        Title = "Consoles";
        AutomationId = "ConsolesPage";
        BackgroundColor = Palette.Background;
        var systems = new VerticalStackLayout { Spacing = 0 };
        foreach (var system in SystemFolders.All)
        {
            systems.Add(SystemBlock(system));
            systems.Add(Chrome.Rule());
        }
        var proof = Button("Network proof", async () => await Navigation.PushAsync(new ProofPage(_state)));
        var host = Button("Host proof", async () => await Navigation.PushAsync(new HostProofPage(_state)));
        var tools = new HorizontalStackLayout { Spacing = Chrome.Dp(8), Children = { proof, host } };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = Chrome.Thick(28, 22, 28, 28),
                Spacing = Chrome.Dp(16),
                Children =
                {
                    new Label
                    {
                        Text = "Choose the games folder for each console. The PlayStation 2 and Xbox BIOS folders stay out of the library.",
                        TextColor = Palette.Muted,
                        HorizontalTextAlignment = TextAlignment.Start
                    },
                    _status,
                    systems,
                    new Label
                    {
                        Text = "Network",
                        TextColor = Palette.Text,
                        FontSize = Chrome.Dp(20),
                        FontAttributes = FontAttributes.Bold,
                        HorizontalTextAlignment = TextAlignment.Start,
                        Margin = Chrome.Thick(0, 8, 0, 0)
                    },
                    tools
                }
            }
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        foreach (var line in _paths)
            line.Refresh();
    }

    View SystemBlock(LibrarySystem system)
    {
        var path = new PathLine(system);
        _paths.Add(path);
        var button = Button("Choose folder", () => ChooseAsync(system, path));
        button.AutomationId = "Choose-" + system;
        return new VerticalStackLayout
        {
            Padding = Chrome.Thick(0, 12, 0, 12),
            Spacing = Chrome.Dp(6),
            Children =
            {
                new Label
                {
                    Text = SystemFolders.Name(system),
                    TextColor = Palette.Text,
                    FontSize = Chrome.Dp(20),
                    FontAttributes = FontAttributes.Bold,
                    HorizontalTextAlignment = TextAlignment.Start
                },
                path,
                button
            }
        };
    }

    async Task ChooseAsync(LibrarySystem system, PathLine path)
    {
        try
        {
            var error = await SystemFolders.PickAsync(system);
            path.Refresh();
            _status.Text = error ?? "";
            await _state.ScanLibraryAsync();
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
    }

    static Button Button(string text, Func<Task> action)
    {
        var button = Chrome.Plain(new Button { Text = text });
        button.Clicked += async (_, _) => await action();
        return button;
    }

    sealed class PathLine : Label
    {
        readonly LibrarySystem _system;

        public PathLine(LibrarySystem system)
        {
            _system = system;
            TextColor = Palette.Muted;
            FontSize = Chrome.Dp(13);
            HorizontalTextAlignment = TextAlignment.Start;
            LineBreakMode = LineBreakMode.CharacterWrap;
            Refresh();
        }

        public void Refresh() => Text = SystemFolders.Line(_system);
    }
}
