using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SynCore.App;

// Keeps the selected side cover central, including when wrapping the library.
public sealed class ConsoleCarouselPanel : Panel
{
    private readonly Dictionary<UIElement,Rect> slots=[];
    private static DependencyProperty Register(string name,Type type,object value)=>DependencyProperty.Register(name,type,typeof(ConsoleCarouselPanel),new FrameworkPropertyMetadata(value,FrameworkPropertyMetadataOptions.AffectsMeasure|FrameworkPropertyMetadataOptions.AffectsArrange));
    public static readonly DependencyProperty PositionProperty=Register(nameof(Position),typeof(string),"Arriba");
    public static readonly DependencyProperty SelectedIndexProperty=Register(nameof(SelectedIndex),typeof(int),0);
    public static readonly DependencyProperty SpacingProperty=Register(nameof(Spacing),typeof(int),10);
    public static readonly DependencyProperty FocusScaleProperty=Register(nameof(FocusScale),typeof(double),1.1);
    public static readonly DependencyProperty ReducedMotionProperty=Register(nameof(ReducedMotion),typeof(bool),false);
    public string Position {get=>(string)GetValue(PositionProperty);set=>SetValue(PositionProperty,value);}
    public int SelectedIndex {get=>(int)GetValue(SelectedIndexProperty);set=>SetValue(SelectedIndexProperty,value);}
    public int Spacing {get=>(int)GetValue(SpacingProperty);set=>SetValue(SpacingProperty,value);}
    public double FocusScale {get=>(double)GetValue(FocusScaleProperty);set=>SetValue(FocusScaleProperty,value);}
    public bool ReducedMotion {get=>(bool)GetValue(ReducedMotionProperty);set=>SetValue(ReducedMotionProperty,value);}
    private bool Side=>Position is "Izquierda" or "Derecha";
    protected override void OnVisualChildrenChanged(DependencyObject added,DependencyObject removed)
    {
        if(removed is UIElement old)slots.Remove(old);
        base.OnVisualChildrenChanged(added,removed);
    }
    protected override Size MeasureOverride(Size available)
    {
        foreach(UIElement child in InternalChildren)child.Measure(new Size(176,340));
        return Side?new Size(520,820):new Size(InternalChildren.Count*176+Math.Max(0,InternalChildren.Count-1)*Spacing+176*(FocusScale-1),340);
    }
    protected override Size ArrangeOverride(Size size)
    {
        double x=0;
        for(int i=0;i<InternalChildren.Count;i++)
        {
            var child=InternalChildren[i];Rect rect;
            if(Side)
            {
                int delta=i-Math.Max(0,SelectedIndex),count=InternalChildren.Count;
                if(delta>count/2)delta-=count;if(delta<-(count/2))delta+=count;
                double centerX=Position=="Izquierda"?size.Width-176*FocusScale/2-20:176*FocusScale/2+20;
                centerX+=(Position=="Izquierda"?-1:1)*70*Math.Abs(delta);
                var step=132*FocusScale+132*.55+Spacing;
                rect=new Rect(centerX-88,size.Height/2+delta*step-170,176,340);
                child.Opacity=Math.Abs(delta)>1?0:delta==0?1:.72;
                child.IsHitTestVisible=Math.Abs(delta)<=1;
                SetZIndex(child,delta==0?2:0);
            }
            else
            {
                double reserved=176*(i==SelectedIndex?FocusScale:1);
                rect=new Rect(x+(reserved-176)/2,(size.Height-340)/2,176,340);x+=reserved+Spacing;
                child.Opacity=1;child.IsHitTestVisible=true;
            }
            child.Arrange(rect);
            if(Side&&!ReducedMotion&&slots.TryGetValue(child,out var previous)&&previous!=rect&&Math.Abs(previous.Y-rect.Y)<size.Height&&child.RenderTransform is TransformGroup group&&group.Children.Count>1&&group.Children[1] is TranslateTransform offset)
            {
                var duration=TimeSpan.FromMilliseconds(160);var easing=new CubicEase{EasingMode=EasingMode.EaseOut};
                var fromX=previous.X-rect.X+offset.X;var fromY=previous.Y-rect.Y+offset.Y;
                offset.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(fromX,0,duration){EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
                offset.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(fromY,0,duration){EasingFunction=easing},HandoffBehavior.SnapshotAndReplace);
            }
            else if((!Side||ReducedMotion||!slots.TryGetValue(child,out var oldRect)||oldRect!=rect)&&child.RenderTransform is TransformGroup transforms&&transforms.Children.Count>1&&transforms.Children[1] is TranslateTransform translation){translation.BeginAnimation(TranslateTransform.XProperty,null);translation.BeginAnimation(TranslateTransform.YProperty,null);}
            slots[child]=rect;
        }
        return size;
    }
}
