using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SynCore.App;

public partial class ConsoleGameDetails : UserControl
{
    private ConsoleShellViewModel? viewModel;
    private int descriptionRevision;
    public Button PrimaryAction=>PlayButton;
    public Button PlayAction=>PlayButton;
    public Button MoreAction=>MoreButton;

    public ConsoleGameDetails()
    {
        InitializeComponent();
        Loaded+=(_,_)=>{Attach(DataContext as ConsoleShellViewModel);RestartDescription();};
        Unloaded+=(_,_)=>{DescriptionOffset.BeginAnimation(TranslateTransform.YProperty,null);Attach(null);};
        DataContextChanged+=(_,args)=>Attach(args.NewValue as ConsoleShellViewModel);
        DescriptionViewport.SizeChanged+=(_,_)=>RestartDescription();
    }

    private void Attach(ConsoleShellViewModel? next)
    {
        if(ReferenceEquals(viewModel,next))return;
        if(viewModel is not null)viewModel.PropertyChanged-=OnViewModelChanged;
        viewModel=next;
        if(viewModel is not null)viewModel.PropertyChanged+=OnViewModelChanged;
        RestartDescription();
    }

    private void OnViewModelChanged(object? sender,PropertyChangedEventArgs args)
    {
        if(args.PropertyName is nameof(ConsoleShellViewModel.DisplayedDescription) or nameof(ConsoleShellViewModel.ReducedAnimations))RestartDescription();
    }

    private void RestartDescription()
    {
        var revision=++descriptionRevision;
        DescriptionOffset.BeginAnimation(TranslateTransform.YProperty,null);
        DescriptionOffset.Y=0;
        if(!IsLoaded||viewModel?.ReducedAnimations==true)return;
        Dispatcher.BeginInvoke(() =>
        {
            if(revision!=descriptionRevision||!IsLoaded||viewModel?.ReducedAnimations==true)return;
            DescriptionText.Measure(new Size(DescriptionViewport.ActualWidth,double.PositiveInfinity));
            var overflow=Math.Max(0,Math.Max(DescriptionText.ActualHeight,DescriptionText.DesiredSize.Height)-DescriptionViewport.ActualHeight);
            if(overflow<=1)return;
            overflow+=2;
            var travel=TimeSpan.FromSeconds(overflow/12);
            var animation=new DoubleAnimationUsingKeyFrames{RepeatBehavior=RepeatBehavior.Forever};
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.Zero)));
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3))));
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3)+travel)));
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(-overflow,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(6)+travel)));
            DescriptionOffset.BeginAnimation(TranslateTransform.YProperty,animation,HandoffBehavior.SnapshotAndReplace);
        },DispatcherPriority.Loaded);
    }
}
