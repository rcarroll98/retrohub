using System.Globalization;
using RetroHub.Sync;
namespace RetroHub.App;

// A real navigation page lets the existing controller focus system operate the
// choices, rather than leaving gamepad events behind a native action sheet.
sealed class EmulatorSettingPage : ContentPage
{
    public EmulatorSettingPage(AppState state,EmulatorEngine engine,string? game,EmulatorSetting setting)
    {
        Title=setting.Label;BackgroundColor=Palette.Background;
        var body=new VerticalStackLayout {Padding=24,Spacing=12};Content=new ScrollView {Content=body};
        var catalog=state.Catalog!;
        var status=new Label {TextColor=Palette.Text};
        var entry=new Entry {Text=EmulatorSettings.Effective(catalog,engine,game,setting),TextColor=Palette.Text};
        void Refresh()=>status.Text="Configured: "+setting.Display(EmulatorSettings.Effective(catalog,engine,game,setting))+" · Restart the game to apply.";
        void Add(string title,Action action){var button=new Button {Text=title};Chrome.Plain(button);button.Clicked+=(_,_)=>action();body.Add(button);}
        void Save(string? value)
        {
            try{EmulatorSettings.Save(catalog,engine,game,setting,value);entry.Text=EmulatorSettings.Effective(catalog,engine,game,setting);Refresh();}
            catch(Exception ex){status.Text=ex.Message;}
        }
        body.Add(new Label {Text=setting.Section+" · "+setting.Key,TextColor=Palette.Text});body.Add(status);Refresh();
        if(setting.ReadOnly.Length>0)body.Add(new Label {Text=setting.ReadOnly,TextColor=Palette.Text});
        else
        {
            var values=setting.Type=="bool"?new[]{"false","true"}:setting.Values;
            var labels=setting.Type=="bool"?new[]{"Off","On"}:setting.Choices;
            for(int i=0;i<values.Length;i++){string value=values[i];Add(labels[i],()=>Save(value));}
            if(values.Length==0)
            {
                body.Add(entry);
                if(setting.Type is "int" or "uint" or "float")
                {
                    void Adjust(int direction)
                    {
                        if(double.TryParse(entry.Text,CultureInfo.InvariantCulture,out var value))Save((value+direction*(setting.Step>0?setting.Step:1)).ToString(CultureInfo.InvariantCulture));
                    }
                    Add("Decrease",()=>Adjust(-1));Add("Increase",()=>Adjust(1));
                }
                Add("Save value",()=>Save(entry.Text??""));
            }
            Add(game is null?"Use emulator default":"Use device default",()=>Save(null));
        }
        Add("Back to settings",()=>_ = Navigation.PopAsync());
    }
}
