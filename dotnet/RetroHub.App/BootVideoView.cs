namespace RetroHub.App;

sealed class BootVideoView : View
{
    public static readonly BindableProperty FilePathProperty=BindableProperty.Create(nameof(FilePath),typeof(string),typeof(BootVideoView));
    public string? FilePath { get=>(string?)GetValue(FilePathProperty);set=>SetValue(FilePathProperty,value); }
    public static readonly BindableProperty HoldFrameProperty=BindableProperty.Create(nameof(HoldFrame),typeof(bool),typeof(BootVideoView),false);
    public bool HoldFrame {get=>(bool)GetValue(HoldFrameProperty);set=>SetValue(HoldFrameProperty,value);}
    public event Action? Started;
    public event Action? Finished;
    public event Action? SkipRequested;
    internal void Complete()=>Dispatcher.Dispatch(()=>Finished?.Invoke());
    internal void Playing()=>Dispatcher.Dispatch(()=>Started?.Invoke());
    internal void Skip()=>Dispatcher.Dispatch(()=>SkipRequested?.Invoke());
}
