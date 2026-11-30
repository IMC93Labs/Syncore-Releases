using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SynCore.App.Services;

namespace SynCore.App;

// The pad moves as the screen looks, and lists only show whole rows.
public partial class ConsoleGameEditorOverlay
{
    private const string SearchImagesLabel="Buscar nuevas imágenes";
    private int lastMediaColumn;

    private Button[][] FocusRows()
    {
        Button[] footer=[CancelButton,SaveButton];
        if(editorTab==1)return[MediaButtons(),[SearchImagesButton],footer];
        return[..RootButtons().Where(button=>!footer.Contains(button)).Select(button=>new[]{button}),footer];
    }

    private void MoveRootFocus(ConsoleAction action)
    {
        var buttons=RootButtons();
        var current=Keyboard.FocusedElement is Button focused&&buttons.Contains(focused)?focused:buttons[Math.Clamp(CurrentFocusIndex,0,buttons.Length-1)];
        var rows=FocusRows();var row=Array.FindIndex(rows,values=>values.Contains(current));var column=Array.IndexOf(rows[row],current);
        if(action is ConsoleAction.Left or ConsoleAction.Right)column=Math.Clamp(column+(action==ConsoleAction.Right?1:-1),0,rows[row].Length-1);
        else
        {
            var next=Math.Clamp(row+(action==ConsoleAction.Down?1:-1),0,rows.Length-1);
            if(next==row)return;
            row=next;
            // Going down to the footer lands on "Guardar"; going back up returns to the image last visited.
            column=row==rows.Length-1?rows[row].Length-1:editorTab==1&&row==0?lastMediaColumn:0;
        }
        var target=rows[row][column];
        CurrentFocusIndex=Array.IndexOf(buttons,target);target.Focus();Reveal(target);
    }

    // Information rows are contiguous and equal, so no extra margin: it would leave half a row showing.
    private void Reveal(Button button)
    {
        if(editorTab==0)button.BringIntoView();
        else button.BringIntoView(new Rect(-8,-8,button.ActualWidth+16,button.ActualHeight+16));
    }

    private void KeepWholeRows()
    {
        ((FrameworkElement)EditorScroll.Parent).SizeChanged+=(_,_)=>FitInformationRows();
        NameButton.SizeChanged+=(_,_)=>FitInformationRows();
        ((FrameworkElement)MediaCandidates.Parent).SizeChanged+=(_,_)=>FitMediaRows();
        MultimediaScroll.SizeChanged+=(_,_)=>FitImageCards();
        MediaCandidates.ItemContainerGenerator.StatusChanged+=(_,_)=>Dispatcher.BeginInvoke(FitMediaRows,System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // On short screens the pictures shrink so a focused card is seen whole.
    private void FitImageCards()
    {
        var available=MultimediaScroll.ActualHeight-MultimediaScroll.Padding.Top-MultimediaScroll.Padding.Bottom;
        if(available<=0)return;
        // Besides the picture, a card holds its title, status and padding, and grows a little with focus.
        var picture=addGameFitLayout?205:Math.Clamp(available-175,80,205);
        foreach(var image in new[]{CoverPreview,BackgroundPreview,LogoPreview})image.Height=picture;
        foreach(var card in MediaButtons())card.MinHeight=Math.Min(290,picture+85);
    }

    private void FitInformationRows()
    {
        var available=EditorScroll.Parent is Grid grid&&grid.RowDefinitions.Count>1?grid.RowDefinitions[1].ActualHeight:0;
        // The new-game layout shows every row without scrolling.
        Fit(EditorScroll,addGameFitLayout?0:available,NameButton.ActualHeight,0);
    }

    private void FitMediaRows()
    {
        var item=MediaCandidates.Items.Count>0?MediaCandidates.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem:null;
        var chrome=MediaCandidates.Padding.Top+MediaCandidates.Padding.Bottom+MediaCandidates.BorderThickness.Top+MediaCandidates.BorderThickness.Bottom;
        Fit(MediaCandidates,addGameFitLayout?0:((FrameworkElement)MediaCandidates.Parent).ActualHeight,
            item is null?0:item.ActualHeight+item.Margin.Top+item.Margin.Bottom,chrome);
    }

    private static void Fit(FrameworkElement list,double available,double rowHeight,double chrome)
    {
        var rows=rowHeight>0?Math.Floor((available-chrome+.5)/rowHeight):0;
        var height=rows>=1?rows*rowHeight+chrome:double.PositiveInfinity;
        var alignment=rows>=1?VerticalAlignment.Top:VerticalAlignment.Stretch;
        if(list.VerticalAlignment!=alignment)list.VerticalAlignment=alignment;
        if(Math.Abs(list.MaxHeight-height)>.1||double.IsInfinity(list.MaxHeight)!=double.IsInfinity(height))list.MaxHeight=height;
    }
}
