using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class PcSearchFilterLayoutTests
{
    public static IEnumerable<object[]> Cases(){foreach(var width in new[]{760,1180,1920})foreach(var scale in new[]{1d,1.25,1.5})foreach(var maximized in new[]{false,true})yield return [width,scale,maximized];}
    [Theory] [MemberData(nameof(Cases))]
    public void SearchCaretAndSelectorsFitAtEveryViewport(int width,double scale,bool maximized)=>WpfTestHost.Run(()=>
    {
        var model=new MainViewModel(true);model.CurrentPage="Library";var window=new MainWindow(model,true){Width=width,Height=760,ShowActivated=false,Left=-10000};window.Show();if(maximized)window.WindowState=WindowState.Maximized;
        var surface=(FrameworkElement)window.Content;surface.LayoutTransform=new ScaleTransform(scale,scale);window.UpdateLayout();
        var search=(TextBox)window.FindName("LibrarySearchBox");var placeholder=(TextBlock)window.FindName("LibrarySearchPlaceholder");var filter=(ComboBox)window.FindName("LibraryFilterSelector");var sort=(ComboBox)window.FindName("LibrarySortSelector");
        // This layout fixture has no business services. Verify the production bindings,
        // then edit only the controls; repository-level search/filter tests run separately.
        Assert.Equal("SearchText",search.GetBindingExpression(TextBox.TextProperty)!.ParentBinding.Path.Path);
        Assert.Equal("LibraryFilter",filter.GetBindingExpression(ComboBox.SelectedItemProperty)!.ParentBinding.Path.Path);
        Assert.Equal("LibrarySort",sort.GetBindingExpression(ComboBox.SelectedValueProperty)!.ParentBinding.Path.Path);
        System.Windows.Data.BindingOperations.ClearBinding(search,TextBox.TextProperty);
        System.Windows.Data.BindingOperations.ClearBinding(filter,ComboBox.SelectedItemProperty);
        System.Windows.Data.BindingOperations.ClearBinding(sort,ComboBox.SelectedValueProperty);
        foreach(var text in new[]{"A","ACE COMBAT 7","Texto largo de búsqueda para comprobar desplazamiento y selección 0123456789"})
        {
            search.Text=text;search.Select(0,1);search.ScrollToHorizontalOffset(0);window.UpdateLayout();window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.DataBind);
            Assert.Equal(text,search.Text);Assert.Equal(1,search.SelectionLength);Assert.Equal(Visibility.Collapsed,placeholder.Visibility);
            var rect=search.GetRectFromCharacterIndex(0);Assert.False(rect.IsEmpty);Assert.True(rect.Top>=0&&rect.Bottom<=search.ActualHeight,$"Text clipped {rect} / {search.ActualHeight}");Assert.InRange(rect.Top+rect.Height/2,search.ActualHeight/2-2,search.ActualHeight/2+2);Assert.InRange(rect.Left,33,39);
        }
        search.Text="";window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.DataBind);window.UpdateLayout();Assert.Equal(Visibility.Visible,placeholder.Visibility);
        foreach(var label in new[]{"Todos","Instalados","No instalados"})
        {
            Assert.Contains(label,filter.Items.Cast<string>());filter.SelectedItem=label;window.UpdateLayout();Assert.Equal(label,filter.SelectedItem);AssertFits(label,filter,50);
        }
        foreach(var item in sort.Items.Cast<ComboBoxItem>()){sort.SelectedValue=item.Tag;window.UpdateLayout();Assert.Equal(item.Tag,sort.SelectedValue);AssertFits(item.Content.ToString()!,sort,50);}
        var controls=new FrameworkElement[]{search,filter,sort,(Button)window.FindName("LibraryConsoleButton"),(Button)window.FindName("LibrarySizeDownButton"),(Button)window.FindName("LibrarySizeUpButton"),(Button)window.FindName("LibraryViewToggleButton")};var middle=search.TranslatePoint(new Point(0,search.ActualHeight/2),window).Y;
        foreach(var control in controls){Assert.Equal(38,control.ActualHeight,1);Assert.InRange(control.TranslatePoint(new Point(0,control.ActualHeight/2),window).Y,middle-1,middle+1);}
        if(width==1180&&!maximized){search.Text="Buscar texto";window.UpdateLayout();Snapshot(window,$"header-{scale}");}window.Close();
    });
    private static void AssertFits(string text,ComboBox box,double reserved){var label=new TextBlock{Text=text,FontSize=box.FontSize,FontFamily=box.FontFamily};label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));Assert.True(label.DesiredSize.Width<=box.ActualWidth-reserved,$"{text}: {label.DesiredSize.Width} > {box.ActualWidth-reserved}");}
    private static void Snapshot(Window window,string name){var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"SynCore.sln")))root=root.Parent;var dir=Path.Combine(root!.FullName,"artifacts/pc-search-filters-20261016/visual");Directory.CreateDirectory(dir);var surface=(FrameworkElement)window.Content;var image=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(dir,name+".png"));encoder.Save(file);}
}
