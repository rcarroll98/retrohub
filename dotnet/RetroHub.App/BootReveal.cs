namespace RetroHub.App;

static class BootReveal
{
    public static void Blur(VisualElement library,double amount)
    {
#if ANDROID
        if(!OperatingSystem.IsAndroidVersionAtLeast(31)||library.Handler?.PlatformView is not Android.Views.View view)return;
        if(amount<.1){view.SetRenderEffect(null);return;}
        float radius=(float)(amount*(view.Resources?.DisplayMetrics?.Density??1));
        using var effect=Android.Graphics.RenderEffect.CreateBlurEffect(radius,radius,Android.Graphics.Shader.TileMode.Clamp!);
        view.SetRenderEffect(effect);
#endif
    }
}
