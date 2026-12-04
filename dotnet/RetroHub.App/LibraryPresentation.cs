using RetroHub.Sync;

namespace RetroHub.App;

static class LibraryPresentation
{
    public static View Disclosure(string title,View content)
    {
        content.IsVisible=false;
        var toggle=Chrome.Plain(new Button { Text="▸ "+title,FontSize=14,HorizontalOptions=LayoutOptions.Start });
        toggle.FontSize=14; toggle.Padding=new Thickness(10,6); toggle.MinimumHeightRequest=38; toggle.HeightRequest=38; toggle.MinimumWidthRequest=0;
        toggle.Clicked+=(_,_)=> { content.IsVisible=!content.IsVisible; toggle.Text=(content.IsVisible?"▾ ":"▸ ")+title; };
        return new VerticalStackLayout { Spacing=10,Children={toggle,content} };
    }
    public static readonly Color Background=Color.FromArgb("#242930");
    public static readonly Color Panel=Color.FromArgb("#2c323b");
    public static View Hero(LibraryEntry game, bool compact=false,Catalog? catalog=null,string? heading=null,string? subheading=null)
    {
        double height=compact?176:DeviceInfo.Idiom==DeviceIdiom.Desktop?300:190;
        var theme=ArtworkRecipe.Theme(game.SystemName);
        var hero=new Grid { HeightRequest=height,BackgroundColor=Color.FromArgb(theme.Dark),HorizontalOptions=LayoutOptions.Fill,IsClippedToBounds=true,AutomationId="GameHeroArtwork" };
        if(LibraryText.BannerPath(game.Id) is { } banner)
            hero.Add(new Image { Source=ImageSource.FromStream(()=>File.OpenRead(banner)),Aspect=Aspect.AspectFit,HorizontalOptions=LayoutOptions.Fill,VerticalOptions=LayoutOptions.Fill });
        else
        {
            var image=ArtworkService.Cover(game,height*.67,height,catalog);
            var art=new Grid { ColumnDefinitions={new ColumnDefinition(new GridLength(.38,GridUnitType.Star)),new ColumnDefinition(new GridLength(.62,GridUnitType.Star))} };
            art.Add(image,1); hero.Add(art);
        }
        hero.Add(new BoxView { Color=Colors.Transparent,InputTransparent=true,Background=new LinearGradientBrush
        { StartPoint=new Point(0,1),EndPoint=new Point(.7,0),GradientStops=new GradientStopCollection
            { new GradientStop(Color.FromArgb("#CC11151B"),0),new GradientStop(Colors.Transparent,1) } } });
        var caption=new VerticalStackLayout { VerticalOptions=LayoutOptions.End,HorizontalOptions=LayoutOptions.Fill,Padding=new Thickness(compact?14:24,16),Spacing=6 };
        caption.Add(new Label { Text=heading??game.Title,TextColor=Colors.White,FontSize=compact?18:30,FontAttributes=FontAttributes.Bold,MaxLines=2,LineBreakMode=LineBreakMode.TailTruncation,AutomationId="GameHeroTitle" });
        if(!compact) caption.Add(new Label { Text=subheading??LibraryText.SystemLabel(game.SystemName),TextColor=Color.FromArgb("#B7C9DE"),FontSize=13 });
        hero.Add(caption); return hero;
    }
    public static View Poster(LibraryEntry game,double width,double height,Catalog? catalog=null)
    {
        var poster=new Grid { WidthRequest=width,HeightRequest=height,IsClippedToBounds=true };
        poster.Add(ArtworkService.Cover(game,width,height,catalog));
        SemanticProperties.SetDescription(poster,game.Title+" · "+LibraryText.SystemLabel(game.SystemName));
        return poster;
    }
    public static View Stat(string heading,Label value)
    {
        value.FontSize=12; value.TextColor=Color.FromArgb("#C4CDD6"); value.LineBreakMode=LineBreakMode.WordWrap;
        return new VerticalStackLayout { Spacing=4,Padding=new Thickness(8),WidthRequest=220,Children=
        {new Label { Text=heading.ToUpperInvariant(),TextColor=Color.FromArgb("#8997A5"),FontSize=11,FontAttributes=FontAttributes.Bold },value} };
    }
    public static Label Heading(string text)=>new(){Text=text,TextColor=Palette.Text,FontSize=17,FontAttributes=FontAttributes.Bold};
}
