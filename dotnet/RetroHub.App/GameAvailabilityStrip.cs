using Microsoft.Maui.Graphics;
using RetroHub.Sync;

namespace RetroHub.App;

// Vector glyphs avoid font/emoji differences between Windows and handhelds.
sealed class GameAvailabilityStrip : ContentView,IDrawable
{
    readonly LibraryEntry game;
    readonly Catalog catalog;
    readonly AppState state;
    readonly string downloadKey;
    readonly GraphicsView graphic;
    readonly ArtworkTheme theme;
    GameCardAvailability status;
    bool downloading;
    double fraction;
    GameDownloadPhase? phase;
    bool refreshing;
    DateTime nextStatusPoll;
    static readonly HashSet<GameAvailabilityStrip> Live=[];
    static Microsoft.Maui.Dispatching.IDispatcherTimer? pump;
    public GameAvailabilityStrip(LibraryEntry game,Catalog catalog,AppState state,string downloadKey,double width)
    {
        this.game=game;this.catalog=catalog;this.state=state;this.downloadKey=downloadKey;theme=ArtworkRecipe.Theme(game.SystemName);
        WidthRequest=width;HeightRequest=Chrome.Dp(14);InputTransparent=true;
        AutomationId="GameAvailability-"+game.Id;
        graphic=new GraphicsView {Drawable=this,InputTransparent=true};Content=graphic;
        SetStatus(game.Local?GameCardAvailability.Installed:GameCardAvailability.Unavailable);
        Loaded+=(_,_)=>
        {
            ArtworkLoadQueue.Add(this,game.Title+" availability",RefreshAsync,null);Live.Add(this);
            if(pump is null)
            {
                pump=Dispatcher.CreateTimer();pump.Interval=TimeSpan.FromMilliseconds(250);
                pump.Tick+=(_,_)=>{foreach(var strip in Live.ToArray())strip.RefreshTransfer();};
            }
            pump.Start();RefreshTransfer();
        };
        Unloaded+=(_,_)=>{ArtworkLoadQueue.Remove(this);Live.Remove(this);if(Live.Count==0)pump?.Stop();};
    }
    void RefreshTransfer()
    {
        if(!IsLoaded)return;
        // The containing content page owns visibility. Its NavigationPage is a
        // container, not the visible leaf, so do not test ancestors beyond it.
        for(Element? parent=Parent;parent is not null;parent=parent.Parent)
            if(parent is Page page)
            {
                if(!ControllerNavigation.IsVisiblePage(page))return;
                break;
            }
        // Peer connectivity can change without rebuilding the library or
        // changing a download job. Refresh the selected strips off the UI thread.
        if(!refreshing&&DateTime.UtcNow>=nextStatusPoll)_=RefreshAsync(CancellationToken.None);
        var job=state.Downloads.Snapshot(downloadKey);bool active=job?.Active==true;
        double next=job?.Progress.Fraction??0;
        if(job?.Phase==GameDownloadPhase.Completed&&status!=GameCardAvailability.Installed)SetStatus(GameCardAvailability.Installed);
        if(active==downloading&&next==fraction&&phase==job?.Phase)return;
        downloading=active;fraction=next;phase=job?.Phase;
        if(active)SemanticProperties.SetDescription(this,$"Downloading {game.Title}: {next*100:0}%");
        else SetStatus(status);
        graphic.Invalidate();
    }
    async Task RefreshAsync(CancellationToken ct)
    {
        if(refreshing)return;
        refreshing=true;nextStatusPoll=DateTime.UtcNow.AddSeconds(2);
        try
        {
            var next=await Task.Run(()=>
            {
                var current=catalog.UnifiedGame(game.Id)??game;
                bool installed=current.Local||state.Files?.Contains(downloadKey)==true;
                return GameCardStatus.For(installed,catalog.GameDevices(current.Id));
            },ct);
            if(!ct.IsCancellationRequested&&IsLoaded)SetStatus(next);
        }
        catch(OperationCanceledException){}
        catch(Exception e){System.Diagnostics.Debug.WriteLine($"Game availability refresh: {e.Message}");}
        finally{refreshing=false;}
    }
    void SetStatus(GameCardAvailability value)
    {
        status=value;
        SemanticProperties.SetDescription(this,value switch
        {
            GameCardAvailability.Installed=>"Installed on this device",
            GameCardAvailability.Downloadable=>"Available to install from an online paired device",
            _=>"No confirmed online source for this game"
        });
        graphic.Invalidate();
    }
    public void Draw(ICanvas canvas,RectF bounds)
    {
        canvas.FillColor=Color.FromArgb("#30343B");canvas.FillRectangle(bounds);
        float scale=Math.Min(1,(bounds.Height-2)/18);
        if(downloading)
        {
            canvas.FillColor=Color.FromArgb("#22B8E8");
            canvas.FillRectangle(0,bounds.Height-2.5f,(bounds.Width-18*scale-8)*(float)Math.Clamp(fraction,0,1),2.5f);
        }
        canvas.StrokeColor=Color.FromArgb(theme.Accent);
        canvas.SaveState();
        canvas.Translate(downloading?bounds.Width-18*scale-4:(bounds.Width-18*scale)/2,(bounds.Height-18*scale)/2);canvas.Scale(scale,scale);
        canvas.StrokeSize=1.5f;canvas.StrokeLineCap=LineCap.Round;canvas.StrokeLineJoin=LineJoin.Round;
        if(!downloading&&status==GameCardAvailability.Installed)
        {
            var check=new PathF();check.MoveTo(3,9);check.LineTo(7,13);check.LineTo(15,5);canvas.DrawPath(check);
        }
        else
        {
            var cloud=new PathF();cloud.MoveTo(4,12);cloud.CurveTo(0,12,0,6,4,6);
            cloud.CurveTo(4,1,11,1,12,5);cloud.CurveTo(18,5,18,12,13,12);
            if(!downloading&&status==GameCardAvailability.Unavailable){cloud.LineTo(4,12);canvas.DrawPath(cloud);canvas.DrawLine(2,2,16,16);}
            else
            {
                canvas.DrawPath(cloud);canvas.DrawLine(9,9,9,16);canvas.DrawLine(6,13,9,16);canvas.DrawLine(9,16,12,13);
            }
        }
        canvas.RestoreState();
    }
}
