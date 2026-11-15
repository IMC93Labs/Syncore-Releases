using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SynCore.App.Services;

internal static class ConsoleUiMotion
{
    internal static readonly TimeSpan FastFallback=TimeSpan.FromMilliseconds(120);
    internal static readonly TimeSpan NormalFallback=TimeSpan.FromMilliseconds(180);
    internal static readonly TimeSpan ContextFallback=TimeSpan.FromMilliseconds(250);
    private static readonly ConditionalWeakTable<FrameworkElement,MotionState> States=new();

    public static void Show(FrameworkElement overlay,FrameworkElement? panel,bool reduced)
    {
        var state=States.GetOrCreateValue(overlay);var generation=++state.Generation;
        if(state.Presented&&overlay.Visibility==Visibility.Visible&&overlay.IsHitTestVisible)return;
        state.Presented=true;Cancel(overlay);ResetPanel(panel);overlay.Visibility=Visibility.Visible;overlay.IsHitTestVisible=true;overlay.Opacity=1;
        if(reduced)return;
        overlay.Opacity=1;Animate(overlay,UIElement.OpacityProperty,0,1,Duration("ConsoleMotionNormal",NormalFallback),Easing("ConsoleMotionEaseOut",EaseOut));
        if(panel is not null)
        {
            var scale=Scale(panel);scale.ScaleX=scale.ScaleY=1;
            Animate(scale,ScaleTransform.ScaleXProperty,.985,1,Duration("ConsoleMotionNormal",NormalFallback),Easing("ConsoleMotionEaseOut",EaseOut));
            Animate(scale,ScaleTransform.ScaleYProperty,.985,1,Duration("ConsoleMotionNormal",NormalFallback),Easing("ConsoleMotionEaseOut",EaseOut));
        }
        _=generation;
    }

    public static void Hide(FrameworkElement overlay,FrameworkElement? panel,bool reduced,Action? completed=null)
    {
        var state=States.GetOrCreateValue(overlay);var generation=++state.Generation;state.Presented=false;overlay.IsHitTestVisible=false;Cancel(overlay);
        if(reduced||overlay.Visibility!=Visibility.Visible){FinishHide();return;}
        var animation=new DoubleAnimation(overlay.Opacity,0,Duration("ConsoleMotionFast",FastFallback)){EasingFunction=Easing("ConsoleMotionEaseIn",EaseIn),FillBehavior=FillBehavior.Stop};
        animation.Completed+=(_,_)=>FinishHide();overlay.BeginAnimation(UIElement.OpacityProperty,animation,HandoffBehavior.SnapshotAndReplace);
        if(panel is not null)
        {
            var scale=Scale(panel);Animate(scale,ScaleTransform.ScaleXProperty,scale.ScaleX,.992,Duration("ConsoleMotionFast",FastFallback),Easing("ConsoleMotionEaseIn",EaseIn));
            Animate(scale,ScaleTransform.ScaleYProperty,scale.ScaleY,.992,Duration("ConsoleMotionFast",FastFallback),Easing("ConsoleMotionEaseIn",EaseIn));
        }
        return;

        void FinishHide()
        {
            if(state.Generation!=generation||state.Presented)return;
            Cancel(overlay);overlay.Visibility=Visibility.Collapsed;overlay.Opacity=1;ResetPanel(panel);completed?.Invoke();
        }
    }

    public static void Collapse(FrameworkElement element,FrameworkElement? panel=null)
    {
        var state=States.GetOrCreateValue(element);state.Generation++;state.Presented=false;Cancel(element);element.IsHitTestVisible=false;element.Visibility=Visibility.Collapsed;element.Opacity=1;ResetPanel(panel);
    }

    public static void Complete(FrameworkElement element,FrameworkElement? panel=null)
    {
        var state=States.GetOrCreateValue(element);state.Generation++;state.Presented=element.Visibility==Visibility.Visible;Cancel(element);element.Opacity=1;element.IsHitTestVisible=state.Presented;ResetPanel(panel);
    }

    public static void Crossfade(FrameworkElement content,bool reduced,int direction=0)
    {
        var state=States.GetOrCreateValue(content);state.Generation++;Cancel(content);var translate=Translate(content);translate.X=0;content.Opacity=1;
        if(reduced)return;
        var offset=Math.Clamp(direction,-1,1)*8;
        Animate(content,UIElement.OpacityProperty,.72,1,Duration("ConsoleMotionNormal",NormalFallback),Easing("ConsoleMotionEaseOut",EaseOut));
        Animate(translate,TranslateTransform.XProperty,offset,0,Duration("ConsoleMotionNormal",NormalFallback),Easing("ConsoleMotionEaseOut",EaseOut));
    }

    public static void SwapImage(Image image,ImageSource source,bool reduced)
    {
        var state=States.GetOrCreateValue(image);state.Generation++;image.BeginAnimation(UIElement.OpacityProperty,null);image.Source=source;image.Opacity=1;
        if(!reduced)Animate(image,UIElement.OpacityProperty,.58,1,Duration("ConsoleMotionFast",FastFallback),Easing("ConsoleMotionEaseOut",EaseOut));
    }

    public static void FocusIn(FrameworkElement? element,bool reduced)
    {
        if(reduced||element is null||!element.IsEnabled)return;element.BeginAnimation(UIElement.OpacityProperty,null);element.Opacity=1;Animate(element,UIElement.OpacityProperty,.84,1,Duration("ConsoleMotionFast",FastFallback),Easing("ConsoleMotionEaseOut",EaseOut));
    }

    public static void Confirm(FrameworkElement? element,bool reduced)
    {
        if(reduced||element is null||!element.IsEnabled)return;var animation=new DoubleAnimationUsingKeyFrames{Duration=Duration("ConsoleMotionFast",FastFallback),FillBehavior=FillBehavior.Stop};animation.KeyFrames.Add(new EasingDoubleKeyFrame(1,KeyTime.FromPercent(0)));animation.KeyFrames.Add(new EasingDoubleKeyFrame(.78,KeyTime.FromPercent(.34),Easing("ConsoleMotionEaseIn",EaseIn)));animation.KeyFrames.Add(new EasingDoubleKeyFrame(1,KeyTime.FromPercent(1),Easing("ConsoleMotionEaseOut",EaseOut)));element.BeginAnimation(UIElement.OpacityProperty,animation,HandoffBehavior.SnapshotAndReplace);
    }

    private static Duration Duration(string key,TimeSpan fallback)=>Application.Current?.TryFindResource(key) is Duration value&&value.HasTimeSpan?value:new Duration(fallback);
    private static IEasingFunction Easing(string key,IEasingFunction fallback)=>Application.Current?.TryFindResource(key) as IEasingFunction??fallback;
    private static readonly IEasingFunction EaseOut=Frozen(new CubicEase{EasingMode=EasingMode.EaseOut});
    private static readonly IEasingFunction EaseIn=Frozen(new CubicEase{EasingMode=EasingMode.EaseIn});
    private static IEasingFunction Frozen(CubicEase easing){easing.Freeze();return easing;}
    private static void Animate(UIElement target,DependencyProperty property,double from,double to,Duration duration,IEasingFunction easing)=>target.BeginAnimation(property,new DoubleAnimation(from,to,duration){EasingFunction=easing,FillBehavior=FillBehavior.Stop},HandoffBehavior.SnapshotAndReplace);
    private static void Animate(Animatable target,DependencyProperty property,double from,double to,Duration duration,IEasingFunction easing)=>target.BeginAnimation(property,new DoubleAnimation(from,to,duration){EasingFunction=easing,FillBehavior=FillBehavior.Stop},HandoffBehavior.SnapshotAndReplace);
    private static ScaleTransform Scale(FrameworkElement element){if(element.RenderTransform is ScaleTransform scale)return scale;scale=new();element.RenderTransformOrigin=new(.5,.5);element.RenderTransform=scale;return scale;}
    private static TranslateTransform Translate(FrameworkElement element){if(element.RenderTransform is TranslateTransform translate)return translate;translate=new();element.RenderTransform=translate;return translate;}
    private static void ResetPanel(FrameworkElement? panel){if(panel?.RenderTransform is ScaleTransform scale){scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);scale.ScaleX=scale.ScaleY=1;}}
    private static void Cancel(FrameworkElement element){element.BeginAnimation(UIElement.OpacityProperty,null);if(element.RenderTransform is TranslateTransform translate){translate.BeginAnimation(TranslateTransform.XProperty,null);translate.BeginAnimation(TranslateTransform.YProperty,null);translate.X=translate.Y=0;}}
    private sealed class MotionState{public int Generation;public bool Presented;}
}
