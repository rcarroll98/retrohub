using RetroHub.Sync;

namespace RetroHub.App;

public sealed class EmulatorSettingsPage : ContentPage
{
    readonly AppState state;
    readonly EmulatorEngine? engine;
    readonly string? game;
    readonly VerticalStackLayout body = new() { Spacing = 12, Padding = 24 };
    readonly SearchBar search = new() { Placeholder = "Search emulator settings" };
    bool advanced;
    int searchVersion;
    public EmulatorSettingsPage(AppState state, EmulatorEngine? engine = null, string? game = null)
    {
        this.state=state;this.engine=engine;this.game=game;
        Title=engine is null?"Settings":engine+" settings";
        BackgroundColor=Palette.Background;
        // Keep the input outside the rebuilt results. Detaching it on each
        // keystroke drops Android's keyboard focus after the first character.
        var layout=new Grid {RowDefinitions={new RowDefinition(GridLength.Auto),new RowDefinition(GridLength.Star)}};
        search.IsVisible=engine is not null;
        layout.Add(search,0,0);layout.Add(new ScrollView {Content=body},0,1);
        Content=layout;
        search.TextChanged+=(_,_)=>
        {
            int version=++searchVersion;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(200),()=>{if(version==searchVersion)Render();});
        };
    }
    void Button(string title,Func<Task> action)
    {
        var button=new Button { Text=title,HorizontalOptions=LayoutOptions.Fill };Chrome.Plain(button);
        button.Clicked+=async(_,_)=>await action();body.Add(button);
    }
    void Note(string text)=>body.Add(new Label { Text=text,TextColor=Palette.Text });
    protected override void OnAppearing(){base.OnAppearing();Render();}
    void Render()
    {
        body.Clear();
        if(engine is null)
        {
            Note("Emulator settings · Defaults for this device. Individual games can override these in their pause menu.");
            foreach(var item in new[]{EmulatorEngine.Dolphin,OperatingSystem.IsWindows()?EmulatorEngine.Pcsx2:EmulatorEngine.ArmsX2,EmulatorEngine.Ppsspp,EmulatorEngine.Xbox})
            {
                var selected=item;Button(item.ToString(),()=>Navigation.PushAsync(new EmulatorSettingsPage(state,selected)));
            }
            Button("App settings · folders, pairing and sync",()=>FolderSettings.ShowAsync(this,state));return;
        }
        Note(game is null?"Device defaults · New launches use these settings unless a game overrides them.":"This game · Overrides device defaults.");
        Note("Changes apply when the game is restarted. Advanced options can affect compatibility and performance.");
        Button(advanced?"Advanced options · Switch to standard settings":"Standard settings · Open Advanced options",()=>{advanced=!advanced;Render();return Task.CompletedTask;});
        try
        {
            // One SQLite read per scope; rereading and deserializing preferences
            // for every native option stalls the Android UI during navigation.
            var defaults=state.Catalog is {} source?EmulatorSettings.Overrides(source,engine.Value,null):new Dictionary<string,string>();
            var own=game is not null && state.Catalog is {} gameSource?EmulatorSettings.Overrides(gameSource,engine.Value,game):new Dictionary<string,string>();
            var rows=EmulatorSettings.Schema(engine.Value).Where(r=>r.Advanced==advanced && (string.IsNullOrWhiteSpace(search.Text)||(r.Section+" "+r.Label).Contains(search.Text,StringComparison.OrdinalIgnoreCase)));
            foreach(var section in rows.GroupBy(r=>r.Section).OrderBy(s=>s.Key))
            {
                Note(section.Key);
                foreach(var row in section)
                {
                    var setting=row;
                    string value=own.GetValueOrDefault(setting.Key,defaults.GetValueOrDefault(setting.Key,setting.DefaultValue));
                    Button(setting.Label+" · "+setting.Display(value)+(setting.ReadOnly.Length>0?" · Managed":""),()=>Navigation.PushAsync(new EmulatorSettingPage(state,engine.Value,game,setting)));
                }
            }
            Button("Reset this scope to defaults",async()=>{if(await DisplayAlertAsync("Reset settings",game is null?"Reset this emulator's device defaults? Game overrides stay in place.":"Remove this game's overrides and use device defaults?","Reset","Cancel")){EmulatorSettings.Reset(state.Catalog!,engine.Value,game);Render();}});
        }
        catch(Exception ex){Note("Settings unavailable: "+ex.Message);}
    }
    internal static async Task EditAsync(Page page,AppState state,EmulatorEngine engine,string? game,EmulatorSetting setting)
    {
        if(setting.ReadOnly.Length>0){await page.DisplayAlertAsync(setting.Label,setting.ReadOnly,"OK");return;}
        if(state.Catalog is not {} catalog)return;
        string value=EmulatorSettings.Effective(catalog,engine,game,setting);
        try
        {
            var values=setting.Type=="bool"?new[]{"false","true"}:setting.Values;
            if(values.Length>0)
            {
                var labels=setting.Type=="bool"?new[]{"Off","On"}:setting.Choices;
                string? picked=await page.DisplayActionSheetAsync(setting.Label+" · Restart required","Cancel","Use inherited default",labels.Select((s,i)=>s+(values[i]==value?" · Current":"")).ToArray());
                if(picked=="Use inherited default")EmulatorSettings.Save(catalog,engine,game,setting,null);
                else if(picked is not null && picked!="Cancel")
                {
                    int index=Array.FindIndex(labels,s=>picked==s||picked==s+" · Current");if(index>=0)EmulatorSettings.Save(catalog,engine,game,setting,values[index]);
                }
            }
            else
            {
                var action=await page.DisplayActionSheetAsync(setting.Label+" · Restart required","Cancel",null,"Edit value","Use inherited default");
                if(action=="Use inherited default")EmulatorSettings.Save(catalog,engine,game,setting,null);
                else if(action=="Edit value")
                {
                    string? next=await page.DisplayPromptAsync(setting.Label,setting.Key+"\nDefault: "+setting.DefaultValue+(setting.Maximum>setting.Minimum?$"\nRange: {setting.Minimum}–{setting.Maximum}":""),initialValue:value,maxLength:16384);
                    if(next is not null)EmulatorSettings.Save(catalog,engine,game,setting,next);
                }
            }
        }
        catch(Exception ex){await page.DisplayAlertAsync("Setting not saved",ex.Message,"OK");}
    }
}
