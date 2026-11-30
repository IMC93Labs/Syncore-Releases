using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SynCore.App;

/// <summary>Shows where a paged list is. It only appears when there is more than one page.</summary>
internal sealed class ConsolePageIndicator:Grid
{
    private readonly RowDefinition before=new(),thumb=new(),after=new();
    internal ConsolePageIndicator()
    {
        Width=12;Visibility=Visibility.Collapsed;IsHitTestVisible=false;
        RowDefinitions.Add(before);RowDefinitions.Add(thumb);RowDefinitions.Add(after);
        var track=new Border{CornerRadius=new(6),Background=new SolidColorBrush(Color.FromRgb(28,50,56))};SetRowSpan(track,3);Children.Add(track);
        var handle=new Border{CornerRadius=new(6),Background=new SolidColorBrush(Color.FromRgb(187,250,24)),MinHeight=24};SetRow(handle,1);Children.Add(handle);
    }
    internal int Page{get;private set;}
    internal int Pages{get;private set;}
    internal void Show(int page,int pages)
    {
        Pages=Math.Max(0,pages);Page=Math.Clamp(page,0,Math.Max(0,Pages-1));
        Visibility=Pages>1?Visibility.Visible:Visibility.Collapsed;
        before.Height=new(Page,GridUnitType.Star);thumb.Height=new(1,GridUnitType.Star);after.Height=new(Math.Max(0,Pages-1-Page),GridUnitType.Star);
    }
}
