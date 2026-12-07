using RetroHub.Sync;

namespace RetroHub.App;

static class ConsoleHeading
{
    public static View Recent()=>new Image
    {
        Source="console_recent_glow.png",AutomationId="Section-Recent",
        WidthRequest=Chrome.Dp(147),HeightRequest=Chrome.Dp(54),Aspect=Aspect.AspectFit,
        HorizontalOptions=LayoutOptions.Start
    };
    public static View ShelfTitle(string title, string automationId) => new Label
    {
        Text = title, AutomationId = automationId, TextColor = Colors.White, FontSize = Chrome.Dp(27),
        HeightRequest = Chrome.Dp(54), VerticalTextAlignment = TextAlignment.Center,
        Margin = Chrome.Thick(5, 0), Shadow = new Shadow { Brush = Brush.White, Radius = 12, Opacity = .45f }
    };
    public static View Create(string heading, string system, string automationId)
    {
        var theme=ArtworkRecipe.Theme(system);
        var (asset,width)=theme.Name switch
        {
            "GameCube" => ("console_gamecube.png",200d),
            "PlayStation 2" => ("console_ps2.png",180d),
            "PSP" => ("console_psp.png",210d),
            "Xbox" => ("console_xbox.png",128d),
            "Xbox 360" => ("console_xbox360.png",157d),
            "Wii" => ("console_wii.png",65d),
            "Wii U" => ("console_wiiu.png",100d),
            "GBA" => ("console_gba.png",200d),
            _ => ("",0d)
        };
        if(asset.Length==0) return new Label { Text=heading,AutomationId=automationId,TextColor=Colors.White,FontSize=Chrome.Dp(17),FontAttributes=FontAttributes.Bold,
            HeightRequest=Chrome.Dp(54),VerticalTextAlignment=TextAlignment.Center };
        var logo=new Image
        {
            Source=Path.GetFileNameWithoutExtension(asset)+"_glow.png",WidthRequest=Chrome.Dp(width+24),HeightRequest=Chrome.Dp(54),
            Aspect=Aspect.AspectFit,HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center
        };
        SemanticProperties.SetDescription(logo,heading);
        return new Grid
        {
            AutomationId=automationId,WidthRequest=Chrome.Dp(width+24),HeightRequest=Chrome.Dp(54),HorizontalOptions=LayoutOptions.Start,
            Children={logo}
        };
    }
}
