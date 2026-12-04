using Microsoft.Maui.Handlers;
#if ANDROID
using PlatformMovie=Android.Widget.FrameLayout;
#elif WINDOWS
using PlatformMovie=Microsoft.UI.Xaml.Controls.MediaPlayerElement;
#elif MACCATALYST
using PlatformMovie=RetroHub.App.BootMovieSurface;
#endif

namespace RetroHub.App;

sealed class BootVideoHandler : ViewHandler<BootVideoView,PlatformMovie>
{
    public static readonly IPropertyMapper<BootVideoView,BootVideoHandler> Mapper=new PropertyMapper<BootVideoView,BootVideoHandler>(ViewMapper)
    { [nameof(BootVideoView.FilePath)]=(h,_)=>h.Play(),[nameof(BootVideoView.HoldFrame)]=(h,_)=>h.Hold() };
    public BootVideoHandler():base(Mapper){}
#if ANDROID
    BootTexturePlayer? player;
    protected override PlatformMovie CreatePlatformView()
    {
        var frame=new PlatformMovie(Context);frame.SetBackgroundColor(Android.Graphics.Color.Black);
        player=new BootTexturePlayer(Context) { Focusable=false,FocusableInTouchMode=false };
        frame.AddView(player,new Android.Widget.FrameLayout.LayoutParams(-1,-1,Android.Views.GravityFlags.Center));
        player.Started=()=>VirtualView.Playing();
        player.Completed=()=>VirtualView.Complete();
        player.Tapped=()=>VirtualView.Skip();
        return frame;
    }
    void Play(){if(VirtualView.FilePath is {} path)player?.SetSource(path);}
    void Hold(){if(VirtualView.HoldFrame)player?.Hold();}
    protected override void DisconnectHandler(PlatformMovie view)
    {
        if(player is not null)
        {
            player.Started=null;player.Completed=null;player.Tapped=null;
            player.SurfaceTextureListener=null;
            view.RemoveView(player);player.Stop();player=null;
        }
        base.DisconnectHandler(view);
    }
#elif WINDOWS
    Windows.Media.Playback.MediaPlayer? player;
    protected override PlatformMovie CreatePlatformView()
    {
        var view=new PlatformMovie { AreTransportControlsEnabled=false,Stretch=Microsoft.UI.Xaml.Media.Stretch.Uniform,AutoPlay=true,
            Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
        var current=new Windows.Media.Playback.MediaPlayer { IsMuted=true,AutoPlay=true };player=current;
        current.MediaOpened+=(_,_)=>{if(!ReferenceEquals(player,current))return;if(VirtualView.HoldFrame)current.Pause();else VirtualView.Playing();};
        player.MediaEnded+=(_,_)=>VirtualView.Complete();player.MediaFailed+=(_,_)=>VirtualView.Complete();
        view.SetMediaPlayer(player);view.PointerPressed+=(_,_)=>VirtualView.Skip();return view;
    }
    void Play(){if(VirtualView.FilePath is {} path&&player is not null)player.Source=Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path));}
    void Hold(){if(VirtualView.HoldFrame)player?.Pause();}
    protected override void DisconnectHandler(PlatformMovie view){player?.Pause();view.SetMediaPlayer(null);player?.Dispose();player=null;base.DisconnectHandler(view);}
#elif MACCATALYST
    AVFoundation.AVPlayer? player;
    Foundation.NSObject? ended;
    protected override PlatformMovie CreatePlatformView()=>new() {BackgroundColor=UIKit.UIColor.Black,UserInteractionEnabled=false};
    void Play()
    {
        if(VirtualView.FilePath is not {} path)return;
        player?.Pause();player?.Dispose();ended?.Dispose();
        player=AVFoundation.AVPlayer.FromUrl(Foundation.NSUrl.FromFilename(path));player.Muted=true;
        PlatformView.Movie.Player=player;ended=Foundation.NSNotificationCenter.DefaultCenter.AddObserver(AVFoundation.AVPlayerItem.DidPlayToEndTimeNotification,_=>VirtualView.Complete(),player.CurrentItem);
        player.Play();VirtualView.Playing();
    }
    void Hold(){if(VirtualView.HoldFrame)player?.Pause();}
    protected override void DisconnectHandler(PlatformMovie view){player?.Pause();ended?.Dispose();view.Movie.Player=null;player?.Dispose();view.Movie.Dispose();base.DisconnectHandler(view);}
#endif
}

#if MACCATALYST
sealed class BootMovieSurface : UIKit.UIView
{
    internal AVFoundation.AVPlayerLayer Movie { get; }=new() {VideoGravity=AVFoundation.AVLayerVideoGravity.ResizeAspect};
    public BootMovieSurface(){Layer.AddSublayer(Movie);}
    public override void LayoutSubviews(){base.LayoutSubviews();Movie.Frame=Bounds;}
}
#endif
