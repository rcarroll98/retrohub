using Android.Graphics;
using Android.Media;
using Android.Views;

namespace RetroHub.App;

// TextureView participates in normal view alpha/transform composition. A
// SurfaceView-backed VideoView punches a separate hole through the intro fade.
sealed class BootTexturePlayer : TextureView,TextureView.ISurfaceTextureListener
{
    MediaPlayer? movie;
    Surface? output;
    string? source;
    bool held;
    public Action? Started,Completed,Tapped;
    public BootTexturePlayer(IntPtr handle,Android.Runtime.JniHandleOwnership ownership):base(handle,ownership){}
    public BootTexturePlayer(Android.Content.Context context):base(context)
    {SetOpaque(false);SurfaceTextureListener=this;}
    public override bool OnTouchEvent(MotionEvent? e)
    {if(e?.Action==MotionEventActions.Up)Tapped?.Invoke();return true;}
    public void SetSource(string path){source=path;if(IsAvailable&&SurfaceTexture is {} texture)Prepare(texture);}
    void Prepare(SurfaceTexture texture)
    {
        Stop();
        if(source is null)return;
        try
        {
            output=new Surface(texture);var current=new MediaPlayer();movie=current;
            current.SetSurface(output);current.SetVolume(0,0);current.SetDataSource(source);
            current.Prepared+=(_,_)=>
            {
                if(!ReferenceEquals(movie,current))return;
                Fit();if(!held){current.Start();Started?.Invoke();}
            };
            current.Completion+=(_,_)=>Completed?.Invoke();
            current.Error+=(_,e)=>{e.Handled=true;Completed?.Invoke();};
            current.PrepareAsync();
        }
        catch(Exception){Stop();Completed?.Invoke();}
    }
    public void Hold(){held=true;try{if(movie?.IsPlaying==true)movie.Pause();}catch(Java.Lang.IllegalStateException){}}
    public void Stop()
    {
        var previous=movie;movie=null;
        if(previous is not null){try{previous.Stop();}catch(Java.Lang.IllegalStateException){}previous.Release();previous.Dispose();}
        output?.Dispose();output=null;
    }
    void Fit()
    {
        if(Width<=0||Height<=0||movie is not {} current||current.VideoWidth<=0||current.VideoHeight<=0)return;
        float aspect=current.VideoWidth/(float)current.VideoHeight,box=Width/(float)Height;
        using var transform=new Matrix();
        transform.SetScale(aspect>box?1:aspect/box,aspect>box?box/aspect:1,Width/2f,Height/2f);
        SetTransform(transform);
    }
    public void OnSurfaceTextureAvailable(SurfaceTexture surface,int width,int height)=>Prepare(surface);
    public void OnSurfaceTextureSizeChanged(SurfaceTexture surface,int width,int height)=>Fit();
    public bool OnSurfaceTextureDestroyed(SurfaceTexture surface){Stop();return true;}
    public void OnSurfaceTextureUpdated(SurfaceTexture surface){}
}
