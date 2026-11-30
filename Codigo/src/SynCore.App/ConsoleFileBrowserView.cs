using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Markup;
using SynCore.App.Services;

namespace SynCore.App;
internal sealed class BrowserTile(ConsoleFileEntry entry):INotifyPropertyChanged
{
    public ConsoleFileEntry Entry {get;}=entry;
    public string Name=>Entry.Name;public string Glyph=>Icon is not null?"":Entry.Directory?"\uE8B7":"\uE7C3";
    public string Detail=>Entry.Detail;private ImageSource? icon;public ImageSource? Icon {get=>icon;set{icon=value;PropertyChanged?.Invoke(this,new(nameof(Icon)));PropertyChanged?.Invoke(this,new(nameof(Glyph)));}}private bool selected;
    public bool Selected{get=>selected;set{selected=value;PropertyChanged?.Invoke(this,new(nameof(Selected)));}}
    public event PropertyChangedEventHandler? PropertyChanged;
}
internal sealed class ConsoleFileBrowserView:Grid,IDisposable
{
    private readonly ConsoleFileBrowser browser;
    private readonly ListBox list=new(){Background=Brushes.Transparent,BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly TextBlock title=new(){Text="AÑADIR JUEGO · EXPLORAR",FontSize=30,Foreground=Brushes.White,FontWeight=FontWeights.Bold};
    private readonly StackPanel breadcrumbs=new(){Orientation=Orientation.Horizontal};
    private readonly TextBlock status=new(){FontSize=18,Foreground=new SolidColorBrush(Color.FromRgb(170,190,190))};
    private readonly TextBlock info=new(){FontSize=18,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly WrapPanel toolbar=new();
    private readonly TextBlock legend=new(){Text="Explorar y seleccionar · solo lectura",FontSize=17,Foreground=Brushes.LightGray,TextWrapping=TextWrapping.Wrap};
    private readonly Dictionary<string,int> positions=new(StringComparer.OrdinalIgnoreCase);
    private readonly List<BrowserTile> loaded=[];
    private readonly ConsolePageIndicator pageIndicator=new(){Margin=new(14,4,0,4)};private List<BrowserTile> visible=[];private readonly System.Collections.ObjectModel.ObservableCollection<BrowserTile[]> progressiveRows=[];private int selected,columns=4,section;private string? current;private string query="";private bool foldersOnly,options,showHelpers;private int revision,detailsRevision,filterRevision;
    private readonly SemaphoreSlim iconSlots=new(2,2);private readonly HashSet<BrowserTile> requestedIcons=[];private CancellationTokenSource iconCancellation=new();private BrowserTile? selectedTile;
    private CancellationTokenSource? cancellation;private readonly WrapPanel optionPanel=new(){Visibility=Visibility.Collapsed};
    private Button[] optionButtons=[];private int optionIndex;
    internal event Action<string>? SelectedPath;internal event Action? Cancelled;
    internal event Action<string,string,Action<string>,Action>? KeyboardRequested;
    internal bool IsOpen=>Visibility==Visibility.Visible;
    internal bool ReducedMotion {get;set;}
    internal string? CurrentLocation=>current;
    internal int VisibleCount=>visible.Count;
    internal ConsoleFileBrowserView(string config)
    {
        browser=new(config);Background=new SolidColorBrush(Color.FromRgb(7,16,23));Margin=new(0);Visibility=Visibility.Collapsed;Focusable=true;
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});RowDefinitions.Add(new(){Height=GridLength.Auto});
        var header=new StackPanel{Margin=new(36,25,36,12)};header.Children.Add(title);header.Children.Add(new Border{Child=breadcrumbs,MaxHeight=66});header.Children.Add(toolbar);header.Children.Add(optionPanel);header.Children.Add(status);Children.Add(header);
        var body=new Grid{Margin=new(30,8,30,8)};body.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});body.ColumnDefinitions.Add(new(){Width=GridLength.Auto});body.ColumnDefinitions.Add(new(){Width=new(260)});
        VirtualizingPanel.SetIsVirtualizing(list,true);VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);ScrollViewer.SetCanContentScroll(list,true);ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Disabled);list.SetValue(KeyboardNavigation.TabNavigationProperty,KeyboardNavigationMode.None);list.FocusVisualStyle=null;
        body.Children.Add(list);var panel=new Border{Padding=new(20),Margin=new(20,0,0,0),Background=new SolidColorBrush(Color.FromRgb(15,29,36)),CornerRadius=new(18),Child=info};SetColumn(pageIndicator,1);body.Children.Add(pageIndicator);SetColumn(panel,2);body.Children.Add(panel);SetRow(body,2);Children.Add(body);
        var hintBar=new ConsoleCommandBar();hintBar.SetContextHints((ConsoleAction.Accept,"Abrir / elegir"),(ConsoleAction.Back,"Volver"),(ConsoleAction.None,"Mover"),(ConsoleAction.PreviousPage,"Ubicaciones"),(ConsoleAction.Home,"Página"),(ConsoleAction.Copies,"Buscar"),(ConsoleAction.Details,"Favorito"),(ConsoleAction.Menu,"Opciones"));var footerContent=new StackPanel();legend.HorizontalAlignment=HorizontalAlignment.Center;footerContent.Children.Add(legend);footerContent.Children.Add(hintBar);var footer=new Border{Margin=new(36,12,36,24),Child=footerContent};SetRow(footer,3);Children.Add(footer);
        SizeChanged+=(_,_)=>{var next=browser.Preferences.Grid?Math.Clamp((int)((ActualWidth-360)/210),1,7):1;if(columns!=next){columns=next;Rebuild();}};
        list.PreviewMouseLeftButtonDown+=(_,e)=>{if(FindTile(e.OriginalSource as DependencyObject) is{} tile){Select(visible.IndexOf(tile));if(e.ClickCount==2)_=AcceptAsync();}};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.F2){ToggleView();e.Handled=true;}};
        list.SizeChanged+=(_,_)=>Select(selected);
        // The wheel moves page by page, without wrapping.
        list.PreviewMouseWheel+=(_,e)=>{if(visible.Count>0&&e.Delta!=0){Select(selected+(e.Delta<0?PageSize:-PageSize));e.Handled=true;}};
        BuildToolbar();BuildOptions();SetTemplate();
    }
    private static BrowserTile? FindTile(DependencyObject? node){while(node is not null){if(node is FrameworkElement{DataContext:BrowserTile tile})return tile;node=VisualTreeHelper.GetParent(node);}return null;}
    private void SetTemplate()
    {
        list.ItemTemplate=(DataTemplate)XamlReader.Parse("""
<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><ItemsControl ItemsSource="{Binding}"><ItemsControl.ItemsPanel><ItemsPanelTemplate><UniformGrid Rows="1" Columns="{Binding Tag,RelativeSource={RelativeSource AncestorType=ListBox}}"/></ItemsPanelTemplate></ItemsControl.ItemsPanel><ItemsControl.ItemTemplate><DataTemplate><Border Margin="5" Padding="12" CornerRadius="14" Height="116"><Border.Style><Style TargetType="Border"><Setter Property="Background" Value="#101E26"/><Setter Property="BorderBrush" Value="#29414A"/><Setter Property="BorderThickness" Value="2"/><Style.Triggers><DataTrigger Binding="{Binding Selected}" Value="True"><Setter Property="Background" Value="#37552F"/><Setter Property="BorderBrush" Value="#BBFA18"/><Setter Property="BorderThickness" Value="3"/></DataTrigger></Style.Triggers></Style></Border.Style><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="42"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Glyph}" FontFamily="Segoe MDL2 Assets" FontSize="29" Foreground="#BBFA18" VerticalAlignment="Center"/><Image Source="{Binding Icon}" Width="32" Height="32" VerticalAlignment="Center" HorizontalAlignment="Left"/><StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Name}" Foreground="#F4F8F5" FontSize="20" TextWrapping="Wrap" MaxHeight="60" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Detail}" FontSize="13" Foreground="#A8BCC2" TextTrimming="CharacterEllipsis"/></StackPanel></Grid></Border></DataTemplate></ItemsControl.ItemTemplate></ItemsControl></DataTemplate>
""");
        list.ItemContainerStyle=new(typeof(ListBoxItem));list.ItemContainerStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));list.ItemContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));list.ItemContainerStyle.Setters.Add(new Setter(UIElement.FocusableProperty,false));list.ItemContainerStyle.Setters.Add(new Setter(Control.TemplateProperty,(ControlTemplate)XamlReader.Parse("<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"ListBoxItem\"><ContentPresenter/></ControlTemplate>")));
    }
    private Button Button(string text,Action click){var b=new Button{Content=new TextBlock{Text=text,TextTrimming=TextTrimming.CharacterEllipsis},ToolTip=text,MaxWidth=250,FontSize=18,Padding=new(14,8,14,8),Margin=new(4),Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(21,40,43)),BorderBrush=new SolidColorBrush(Color.FromRgb(100,145,90))};b.Click+=(_,_)=>click();return b;}
    private void BuildToolbar(){toolbar.Children.Clear();foreach(var (text,index) in new[]{("Ubicaciones",0),("Favoritas",1),("Recientes",2)})toolbar.Children.Add(Button(text,()=>ShowLocations(index)));toolbar.Children.Add(Button("Buscar [X]",Search));toolbar.Children.Add(Button("Opciones [Start]",ToggleOptions));if(foldersOnly)toolbar.Children.Add(Button("Elegir esta carpeta",()=>{if(current is not null)SelectedPath?.Invoke(current);}));
        if(browser.Preferences.LastLocation is{} last)toolbar.Children.Add(Button("Última carpeta",()=>_=NavigateAsync(last)));}
    private void BuildOptions(){optionPanel.Children.Clear();Button helpers;optionButtons=[Button("Cuadrícula / lista",ToggleView),Button("Orden A–Z / Z–A",()=>{browser.Preferences.Descending=!browser.Preferences.Descending;_=browser.SaveAsync();_=FilterAsync();}),Button("Quitar búsqueda",()=>{query="";_=FilterAsync();}),(helpers=Button(HelpersLabel,ToggleHelpers)),Button("Cerrar opciones",()=>{options=false;optionPanel.Visibility=Visibility.Collapsed;list.Focus();})];helpers.Tag="helpers";foreach(var b in optionButtons)optionPanel.Children.Add(b);}
    private string HelpersLabel=>showHelpers?"Ocultar instaladores y herramientas":"Mostrar todos los archivos";
    private bool Hidden(BrowserTile tile)=>!showHelpers&&!tile.Entry.Directory&&ConsoleFileBrowser.IsHelperProgram(tile.Entry.Path);
    private void ToggleHelpers(){showHelpers=!showHelpers;if(optionButtons.FirstOrDefault(button=>button.Tag is "helpers") is{} toggle){((TextBlock)toggle.Content).Text=HelpersLabel;toggle.ToolTip=HelpersLabel;}_=FilterAsync();}
    private void ToggleOptions(){options=!options;optionPanel.Visibility=options?Visibility.Visible:Visibility.Collapsed;optionIndex=0;if(options)optionButtons[0].Focus();else list.Focus();}
    private void ToggleView(){browser.Preferences.Grid=!browser.Preferences.Grid;columns=browser.Preferences.Grid?Math.Clamp((int)((ActualWidth-360)/210),1,7):1;_=browser.SaveAsync();Rebuild();}
    internal async Task OpenAsync(bool selectFolder=false)
    {
        foldersOnly=selectFolder;Visibility=Visibility.Visible;
        if(!ReducedMotion&&SystemParameters.ClientAreaAnimation)BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(.6,1,TimeSpan.FromMilliseconds(160)));title.Text=selectFolder?"SELECCIONAR CARPETA":"AÑADIR JUEGO · EXPLORAR";await browser.LoadAsync();columns=browser.Preferences.Grid?Math.Clamp((int)((ActualWidth-360)/210),1,7):1;BuildToolbar();await ShowLocationsAsync(0);list.Focus();
        if(browser.Preferences.LastLocation is{} last)status.Text+=" · Última: "+last;
    }
    private async void ShowLocations(int index){try{await ShowLocationsAsync(index);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){status.Text="No se pudieron consultar las ubicaciones: "+e.Message;}}
    private async Task ShowLocationsAsync(int index)
    {
        CancelEnumeration();var version=revision;section=(index+3)%3;current=null;query="";loaded.Clear();ApplyVisible([]);status.Text="Consultando ubicaciones…";
        var entries=await Task.Run(()=>ConsoleFileBrowser.Locations(section,browser.Preferences));
        if(version!=revision||!IsOpen)return;loaded.AddRange(entries.Select(x=>new BrowserTile(x)));status.Text=section switch{1=>"Carpetas favoritas",2=>"Ubicaciones recientes",_=>"Discos y accesos rápidos"};BuildBreadcrumbs();ApplyVisible(loaded.ToArray());
    }
    private void BuildBreadcrumbs(){breadcrumbs.Children.Clear();breadcrumbs.Children.Add(Button("Inicio",()=>ShowLocations(0)));if(current is null)return;var path=System.IO.Path.GetPathRoot(current)!;breadcrumbs.Children.Add(Button(path,()=>_=NavigateAsync(path)));var walk=path;foreach(var part in current[path.Length..].Split(System.IO.Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries)){walk=System.IO.Path.Combine(walk,part);var target=walk;breadcrumbs.Children.Add(Button(part,()=>_=NavigateAsync(target)));}while(breadcrumbs.Children.Count>4)breadcrumbs.Children.RemoveAt(1);}
    internal async Task NavigateAsync(string path)
    {
        if(current is not null)positions[current]=selected;
        CancelEnumeration();var token=(cancellation=new()).Token;var version=revision;current=path;var restoreIndex=positions.GetValueOrDefault(path);selected=0;query="";loaded.Clear();ApplyVisible([]);BuildBreadcrumbs();status.Text="Leyendo carpeta…";
        try
        {
            await foreach(var batch in ConsoleFileBrowser.EnumerateAsync(path,foldersOnly,token))
            {
                if(version!=revision)return;var tiles=batch.Select(x=>new BrowserTile(x)).ToArray();loaded.AddRange(tiles);tiles=tiles.Where(tile=>!Hidden(tile)).ToArray();status.Text=$"{loaded.Count:N0} elementos · Leyendo…";
                // Append virtual rows; no filesystem work on the dispatcher.
                AppendVisible(tiles);QueueVisibleIcons();await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            if(version!=revision)return;await browser.RememberAsync(path);await FilterAsync();if(version==revision)Select(restoreIndex);
        }
        catch(OperationCanceledException){}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException){if(version==revision)status.Text="Ubicación no disponible o sin permiso. B para volver. "+e.Message;}
        finally{if(version==revision){if(browser.PersistenceError is{} error)status.Text=error;}}
    }
    private async Task FilterAsync()
    {
        var version=revision;var filtering=++filterRevision;var text=query;var source=loaded.Where(tile=>!Hidden(tile)).ToArray();var hiddenCount=loaded.Count-source.Length;var descending=browser.Preferences.Descending;
        var matches=await Task.Run(()=>{var q=source.Where(x=>string.IsNullOrEmpty(text)||x.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase));return descending?q.OrderByDescending(x=>x.Entry.Directory).ThenByDescending(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray():q.OrderByDescending(x=>x.Entry.Directory).ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();});
        if(version!=revision||filtering!=filterRevision||text!=query)return;ApplyVisible(matches);status.Text=(matches.Length==0?"Sin resultados · B para volver":$"{matches.Length:N0} elementos"+(string.IsNullOrEmpty(query)?"":" · Buscar: "+query))+(hiddenCount==0?"":$" · {hiddenCount:N0} instaladores o herramientas ocultos (Opciones para verlos)");
    }
    private void ApplyVisible(BrowserTile[] values){visible=values.ToList();selected=Math.Clamp(selected,0,Math.Max(0,values.Length-1));Rebuild();}
    private int PageRows=>Math.Max(1,(int)(Math.Max(136,list.ActualHeight)/136));
    private int PageSize=>PageRows*Math.Max(1,columns);
    private void AppendVisible(IEnumerable<BrowserTile> values){visible.AddRange(values);Rebuild();}
    private void Rebuild(){list.Tag=columns;Select(selected);Dispatcher.BeginInvoke(QueueVisibleIcons,System.Windows.Threading.DispatcherPriority.Background);}
    private void Select(int index)
    {
        if(visible.Count==0){pageIndicator.Show(0,0);list.ItemsSource=Array.Empty<BrowserTile[]>();info.Text=current??"Elige una ubicación";return;}
        if(selectedTile is not null)selectedTile.Selected=false;selected=Math.Clamp(index,0,visible.Count-1);var tile=visible[selected];selectedTile=tile;tile.Selected=true;
        var page=selected/PageSize;list.ItemsSource=visible.Skip(page*PageSize).Take(PageSize).Chunk(Math.Max(1,columns)).ToArray();list.SelectedIndex=(selected%PageSize)/Math.Max(1,columns);
        legend.Text=$"Página {page+1}/{Math.Max(1,(visible.Count+PageSize-1)/PageSize)} · {visible.Count} elementos";pageIndicator.Show(page,(visible.Count+PageSize-1)/PageSize);
        info.Text=tile.Name+"\n\n"+tile.Detail+(browser.Preferences.Favorites.Contains(tile.Entry.Path,StringComparer.OrdinalIgnoreCase)?"\n\n★ Favorita":"");
        _=LoadDetailsAsync(tile,++detailsRevision);QueueVisibleIcons();

    }
    private void QueueVisibleIcons()
    {
        if(!IsOpen||visible.Count==0)return;
        var first=(selected/PageSize)*PageRows;var count=PageRows;
        // Only realized / nearby rows; two resource readers maximum, no launch or shell handler.
        foreach(var tile in visible.Skip(first*Math.Max(1,columns)).Take(Math.Max(1,count)*Math.Max(1,columns)))
            if(!tile.Entry.Directory&&tile.Icon is null&&requestedIcons.Add(tile))_=LoadIconAsync(tile,iconCancellation.Token);
    }
    private static ScrollViewer? FindScroll(DependencyObject element)
    {
        if(element is ScrollViewer viewer)return viewer;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++){if(FindScroll(VisualTreeHelper.GetChild(element,i)) is{} match)return match;}return null;
    }
    private async Task LoadIconAsync(BrowserTile tile,CancellationToken token)
    {
        try
        {
            await iconSlots.WaitAsync(token);
            try{var icon=await Task.Run(()=>ConsoleFileIconReader.Read(tile.Entry.Path));if(!token.IsCancellationRequested&&IsOpen)tile.Icon=icon;}
            finally{iconSlots.Release();}
        }
        catch(OperationCanceledException){}
    }
    private async Task LoadDetailsAsync(BrowserTile tile,int request)
    {
        var details=await Task.Run(()=>
        {
            try
            {
                var item=tile.Entry.Directory?(FileSystemInfo)new DirectoryInfo(tile.Entry.Path):new FileInfo(tile.Entry.Path);
                var text="\n\nModificado: "+item.LastWriteTime.ToString("g");
                if(!tile.Entry.Directory&&System.IO.Path.GetExtension(tile.Entry.Path).Equals(".exe",StringComparison.OrdinalIgnoreCase))
                {
                    var version=System.Diagnostics.FileVersionInfo.GetVersionInfo(tile.Entry.Path);
                    if(!string.IsNullOrWhiteSpace(version.FileDescription))text+="\n"+version.FileDescription;
                    if(!string.IsNullOrWhiteSpace(version.ProductVersion))text+="\nVersión: "+version.ProductVersion;
                }
                return text+"\n\n"+tile.Entry.Path;
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return "\nDetalles no disponibles";}
        });
        if(request==detailsRevision&&IsOpen&&visible.Count>selected&&ReferenceEquals(visible[selected],tile))
        {
            info.Text+=details;

        }
    }
    private async Task AcceptAsync(){if(visible.Count==0)return;var entry=visible[selected].Entry;if(entry.Directory)await NavigateAsync(entry.Path);else SelectedPath?.Invoke(entry.Path);}
    private void Back(){if(current is null){Cancelled?.Invoke();return;}System.IO.DirectoryInfo? parent;try{parent=System.IO.Directory.GetParent(current);}catch(Exception e)when(e is IOException or ArgumentException or UnauthorizedAccessException){ShowLocations(0);return;}if(parent is null)ShowLocations(0);else _=NavigateAsync(parent.FullName);}
    private void Search()=>KeyboardRequested?.Invoke("Buscar en esta carpeta",query,text=>{query=text;_=FilterAsync();},()=>list.Focus());
    internal void HandleAction(ConsoleAction action)
    {
        if(options){if(action==ConsoleAction.Back||action==ConsoleAction.Menu){ToggleOptions();return;}if(action is ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down){optionIndex=(optionIndex+(action is ConsoleAction.Left or ConsoleAction.Up?-1:1)+optionButtons.Length)%optionButtons.Length;optionButtons[optionIndex].Focus();}if(action==ConsoleAction.Accept)optionButtons[optionIndex].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));return;}
        if(action==ConsoleAction.Back){Back();return;}if(action==ConsoleAction.Menu){ToggleOptions();return;}
        if(action==ConsoleAction.Accept){if(foldersOnly&&Keyboard.FocusedElement is Button b&&b.ToolTip?.ToString()=="Elegir esta carpeta"){if(current is not null)SelectedPath?.Invoke(current);}else _=AcceptAsync();return;}
        if(action is ConsoleAction.NextPage or ConsoleAction.PreviousPage){ShowLocations(section+(action==ConsoleAction.NextPage?1:-1));return;}
        if(action==ConsoleAction.Copies||action==ConsoleAction.Search){Search();return;}
        if(action==ConsoleAction.Details){var path=visible.Count>0&&visible[selected].Entry.Directory?visible[selected].Entry.Path:current;if(path is not null)_=FavoriteAsync(path);return;}
        if(action==ConsoleAction.Home){Select(selected-PageSize);return;}if(action==ConsoleAction.End){Select(selected+PageSize);return;}
        var delta=action switch{ConsoleAction.Left=>-1,ConsoleAction.Right=>1,ConsoleAction.Up=>-columns,ConsoleAction.Down=>columns,_=>0};if(delta!=0){if(foldersOnly&&action==ConsoleAction.Up&&selected<columns){toolbar.Children.OfType<Button>().First(b=>b.ToolTip?.ToString()=="Elegir esta carpeta").Focus();return;}Select((selected+delta+Math.Max(1,visible.Count))%Math.Max(1,visible.Count));list.Focus();}
    }
    private async Task FavoriteAsync(string path){await browser.ToggleFavoriteAsync(path);Select(selected);if(current is null&&section==1)ShowLocations(1);}
    internal void Close(){CancelEnumeration();Visibility=Visibility.Collapsed;}
    private void CancelEnumeration(){iconCancellation.Cancel();iconCancellation.Dispose();iconCancellation=new();requestedIcons.Clear();revision++;detailsRevision++;cancellation?.Cancel();cancellation?.Dispose();cancellation=null;}
    public void Dispose()=>Close();
}
