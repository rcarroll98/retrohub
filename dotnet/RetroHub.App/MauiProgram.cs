using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Handlers;
using UraniumUI;
using UraniumUI.Dialogs;
#if MACCATALYST
using UIKit;
#endif

namespace RetroHub.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
#if RETROHUB_XENDROID
        RetroHub.Sync.EmulatorChoice.Xbox360CoreLinked = true;
#elif WINDOWS
        RetroHub.Sync.EmulatorChoice.Xbox360CoreLinked =
            File.Exists(Path.Combine(AppContext.BaseDirectory, "xbox360", "xenia_canary.exe"));
#endif
        Chrome.Configure();
        ButtonHandler.Mapper.AppendToMapping("RetroHubPlainButton", (handler, _) =>
        {
            try
            {
#if MACCATALYST
                if (handler.PlatformView is UIButton platform)
                {
                    platform.Layer.CornerRadius = 0;
                    platform.Layer.ShadowOpacity = 0;
                    platform.ClipsToBounds = true;
                    var config = platform.Configuration;
                    if (config is not null)
                    {
                        config.CornerStyle = UIButtonConfigurationCornerStyle.Fixed;
                        config.Background.CornerRadius = 0;
                        platform.Configuration = config;
                    }
                }
#endif
            }
            catch (Exception)
            {
            }
        });
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseUraniumUI()
            .ConfigureMauiHandlers(handlers =>
            {
                // UraniumUI replaces every Button handler. Keep the MAUI button so play-page
                // Start/Pause/Resume/Stop and SendClicked stay on the stock control.
                handlers.AddHandler<Button, ButtonHandler>();
                handlers.AddHandler<EmulatorView, EmulatorViewHandler>();
                handlers.AddHandler<BootVideoView, BootVideoHandler>();
            })
            .ConfigureFonts(fonts =>
            {
            });
        builder.Services.Configure<DialogOptions>(options =>
        {
            options.GetBackdropColor = () => Color.FromArgb("#CC000000");
            options.GetDivider = Chrome.Rule;
            options.GetHeader = title => new Grid
            {
                BackgroundColor = Palette.Background,
                Padding = Chrome.Thick(20, 16, 20, 8),
                Children =
                {
                    new Label
                    {
                        Text = title,
                        TextColor = Palette.Text,
                        FontAttributes = FontAttributes.Bold,
                        FontSize = Chrome.Dp(20),
                        HorizontalTextAlignment = TextAlignment.Start
                    }
                }
            };
            options.GetFooter = buttons =>
            {
                var row = new HorizontalStackLayout
                {
                    HorizontalOptions = LayoutOptions.Start,
                    BackgroundColor = Palette.Background,
                    Padding = Chrome.Thick(12, 8, 12, 12),
                    Spacing = Chrome.Dp(8)
                };
                var primary = true;
                foreach (var item in buttons.Reverse())
                {
                    var dismiss = item.Key is "Cancel" or "Close" or "OK" or "Done";
                    var button = new Button { Text = item.Key, Command = item.Value };
                    if (!dismiss && primary)
                    {
                        Chrome.Primary(button);
                        primary = false;
                    }
                    else
                    {
                        Chrome.Plain(button);
                    }
                    row.Add(button);
                }
                return row;
            };
        });
#if DEBUG
        builder.Logging.AddDebug();
#endif
        builder.Services.AddSingleton<AppState>();
        return builder.Build();
    }
}
