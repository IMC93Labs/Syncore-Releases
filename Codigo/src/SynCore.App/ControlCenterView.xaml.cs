using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SynCore.App.Services;
namespace SynCore.App;
internal enum ControlCenterNavigation{Up,Down,Left,Right,Accept,Back}
public partial class ControlCenterView:UserControl
{
    private readonly Dictionary<string,(Border Row,Control? Input,TextBlock Value,TextBlock Help)> rows=[];
    private readonly List<Border> navigation=[];private readonly List<(Border Header,StackPanel Content,TextBlock Caption,string Title)> sections=[];private StackPanel? currentSection;private int expandedSection=-1;private IReadOnlyList<ControllerControlCenterItem> controllerItems=[];private int focusIndex;private bool applying,refreshing;private int pendingAudio;private readonly SemaphoreSlim audioChanges=new(1,1);
    private ControlCenterQuickSnapshot? snapshot;private IControlCenterAudio audio=new WindowsControlCenterAudio();private Func<ControlCenterQuickCommand,Task>? command;
    private string? pendingCommand;
    public ControlCenterView(){InitializeComponent();ConsoleThemeService.ApplyControlPanel(Resources);applying=true;BuildControls();ExpandSection(-1,true);applying=false;SetItems([]);PreviewKeyDown+=OnKey;PreviewMouseDown+=(_,e)=>{var current=e.OriginalSource as DependencyObject;while(current is not null&&current!=this){if(current is Border row&&navigation.Contains(row)){focusIndex=navigation.IndexOf(row);break;}current=VisualTreeHelper.GetParent(current);}};}
    internal void Configure(Func<ControlCenterQuickCommand,Task> apply,IControlCenterAudio? audioSource=null){command=apply;audio=audioSource??new WindowsControlCenterAudio();}
    private string? openingControllerIdentity,appliedTheme;
    internal void SetOpeningController(string? identity){openingControllerIdentity=identity;PresentControllers();}
    internal string? OpeningControllerIdentity=>openingControllerIdentity;
    public void SetItems(IReadOnlyList<ControllerControlCenterItem> items){if(controllerItems.SequenceEqual(items))return;controllerItems=items;PresentControllers();}
    private void PresentControllers(){EmptyState.Visibility=controllerItems.Count==0?Visibility.Visible:Visibility.Collapsed;ControllerRows.ItemsSource=controllerItems.Select((item,index)=>item with{Name=CompactControllerName(item.Name,index),IsGuideOpener=string.Equals(item.Identity,openingControllerIdentity,StringComparison.OrdinalIgnoreCase)}).ToArray();}    public int ItemCount=>ControllerRows.Items.Count;
    private static string CompactControllerName(string name,int index)
    {
        var family=name.Contains("Sony",StringComparison.OrdinalIgnoreCase)||name.Contains("Dual",StringComparison.OrdinalIgnoreCase)?"Sony":name.Contains("Xbox",StringComparison.OrdinalIgnoreCase)?"Xbox":name.Contains("Nintendo",StringComparison.OrdinalIgnoreCase)?"Nintendo":"Pad";
        return $"{family} {index+1}";
    }
    public bool HasControllerSection=>ControllerRows.Parent is not null;
    internal int QuickControlCount=>navigation.Count;
    internal string FocusedQuickKey=>hzConfirmationFocused?(hzConfirmSelected?"frequency-confirm":"frequency-revert"):navigation[focusIndex].Tag as string??"controllers";
    internal void SetQuickSnapshot(ControlCenterQuickSnapshot value)
    {
        if(pendingCommand is not null&&value.CompletedCommandId!=pendingCommand)
        {
            SetMetric("fps",value.FramesPerSecond,"0"," FPS");SetMetric("frametime",value.FrameTimeMilliseconds,"0.0"," ms");SetMetric("cpu",value.CpuUsagePercent,"0"," %",100);SetMetric("gpu",value.GpuUsagePercent,"0"," %",100);SetMetric("gpu-temperature",value.GpuTemperature,"0"," °C",150);SetMetric("cpu-temperature",value.CpuTemperature,"0"," °C",150);return;
        }
        if(value.PerformanceError!=snapshot?.PerformanceError)QuickStatus.Text=value.PerformanceError??"";snapshot=value;if(appliedTheme!=value.Theme){ConsoleThemeService.ApplyControlPanel(Resources);appliedTheme=value.Theme;}applying=true;
        try
        {
            SetToggle("osd",value.OsdEnabled,true);var position=rows["osd-position"];position.Input!.IsEnabled=value.OwnMetrics;osdPosition=Math.Clamp(value.OsdPosition,0,3);UpdatePosition();position.Value.Text=value.OwnMetrics?"":"Se gestiona en RTSS";SetAudio("osd-size",value.OwnMetrics?value.OsdSize:null);SetToggle("fps",value.Fps,value.OwnMetrics);SetToggle("frametime",value.FrameTime,value.OwnMetrics);SetToggle("cpu",value.Cpu,value.OwnMetrics);SetToggle("gpu",value.Gpu,value.OwnMetrics);SetToggle("ram",value.Ram,value.OwnMetrics);SetToggle("vram",value.Vram,value.OwnMetrics);
            SetTemperature("gpu-temperature",value.ShowGpuTemperature,value.GpuTemperature);SetTemperature("cpu-temperature",value.ShowCpuTemperature,value.CpuTemperature);
            SetMetric("fps",value.FramesPerSecond,"0"," FPS");SetMetric("frametime",value.FrameTimeMilliseconds,"0.0"," ms");SetMetric("cpu",value.CpuUsagePercent,"0"," %",100);SetMetric("gpu",value.GpuUsagePercent,"0"," %",100);SetMetric("ram",value.RamUsageBytes/1073741824d,"0.0"," GB");SetMetric("vram",value.GpuVramUsageBytes/1073741824d,"0.0"," GB");
            foreach(var key in new[]{"system-profile","game-priority"}){var item=rows[key];var choice=(ComboBox)item.Input!;choice.IsEnabled=value.GameProcessId.HasValue&&value.GameProcessStart.HasValue&&(key!="game-priority"||value.GamePriorityWritable);if(!choice.IsDropDownOpen)choice.SelectedIndex=key=="system-profile"?value.SystemProfile:value.GamePriority;item.Value.Text=key=="system-profile"?value.SystemProfileText??"Sin lectura disponible":value.GamePriorityText??(choice.IsEnabled?"Sin lectura disponible":"Sin juego activo");}
            rows["game-priority"].Help.Text=value.GameProcessId.HasValue&&!value.GamePriorityWritable?"Windows no permite modificar este proceso elevado o protegido.":"Solo este juego; restaura la prioridad anterior.";SetRates(value.Rates);SetNullableToggle("dlss-enable",value.DlssAvailable?value.DlssState==ControlCenterDlssState.Active:null);rows["dlss-enable"].Value.Text=value.DlssAvailable?(value.DlssState==ControlCenterDlssState.Active?"ON":"OFF"):value.DlssStatus??"No disponible";rows["dlss-enable"].Help.Text=value.DlssStatus??"No disponible";
        }finally{applying=false;}
    }
    internal async Task RefreshAudioAsync()
    {
        if(refreshing||pendingAudio>0)return;refreshing=true;var context=snapshot;
        try
        {
            var value=await Task.Run(()=>audio.Read(context?.GameProcessId,context?.GameProcessStart));if(pendingAudio>0||snapshot?.GameProcessId!=context?.GameProcessId||snapshot?.GameProcessStart!=context?.GameProcessStart)return;
            applying=true;try{SetAudio("windows-volume",value.WindowsVolume);SetNullableToggle("windows-mute",value.WindowsMuted);}finally{applying=false;}
            if(value.Error is not null)QuickStatus.Text=value.Error;
        }
        // Called without anyone waiting for it and from event handlers: an audio failure must never close the Control Center.
        catch(Exception){QuickStatus.Text="El audio no está disponible en este momento.";}
        finally{refreshing=false;}
    }
    private ComboBox? editingChoice;
    internal bool CancelChoice(){var choice=editingChoice??rows.Values.Select(x=>x.Input).OfType<ComboBox>().FirstOrDefault(x=>x.IsDropDownOpen);if(choice?.IsDropDownOpen!=true)return false;ConsoleChoiceInteraction.Attach(choice).Cancel();editingChoice=null;FocusRow();return true;}
    internal bool HandleBack(){if(snapshot?.Rates?.ConfirmHz==true){Changed("frequency-revert","0");return true;}return CancelChoice();}
    internal void BeginNavigation(){hzConfirmationFocused=false;CancelChoice();ExpandSection(-1,true);focusIndex=0;MainScroll.ScrollToTop();if(snapshot?.Rates?.ConfirmHz==true){ExpandSection(2,true);focusIndex=navigation.IndexOf(rows["frequency"].Row);hzConfirmationFocused=true;hzConfirmSelected=false;}FocusRow();_ = RefreshAudioAsync();}
    internal void Navigate(ControlCenterNavigation action)
    {
        if(snapshot?.Rates?.ConfirmHz==true){hzConfirmationFocused=true;if(action==ControlCenterNavigation.Back){HandleBack();return;}if(action is ControlCenterNavigation.Left or ControlCenterNavigation.Right)hzConfirmSelected=action==ControlCenterNavigation.Right;else if(action==ControlCenterNavigation.Accept)Changed(hzConfirmSelected?"frequency-confirm":"frequency-revert","0");FocusRow();return;}
        if(editingChoice?.IsDropDownOpen==true){var edit=ConsoleChoiceInteraction.Attach(editingChoice);if(action==ControlCenterNavigation.Back){CancelChoice();return;}if(action==ControlCenterNavigation.Accept){edit.Commit();editingChoice=null;FocusRow();return;}if(action is ControlCenterNavigation.Up or ControlCenterNavigation.Down)edit.Move(action==ControlCenterNavigation.Up?-1:1);return;}
        if(action==ControlCenterNavigation.Back)return;
        if(action==ControlCenterNavigation.Up){hzConfirmationFocused=false;focusIndex=(focusIndex+navigation.Count-1)%navigation.Count;FocusRow();return;}
        if(action==ControlCenterNavigation.Down){hzConfirmationFocused=false;focusIndex=(focusIndex+1)%navigation.Count;FocusRow();return;}
        var key=FocusedQuickKey;if(key is "frequency-confirm" or "frequency-revert"){if(action is ControlCenterNavigation.Left or ControlCenterNavigation.Right){hzConfirmSelected=action==ControlCenterNavigation.Right;FocusRow();}else if(action==ControlCenterNavigation.Accept)Changed(key,"0");return;}if(key=="frequency"&&action==ControlCenterNavigation.Accept&&snapshot?.Rates?.ConfirmHz==true){hzConfirmationFocused=true;hzConfirmSelected=false;FocusRow();return;}if(key.StartsWith("section-")){if(action==ControlCenterNavigation.Accept)ExpandSection(int.Parse(key[8..],CultureInfo.InvariantCulture));return;}if(!rows.TryGetValue(key,out var row)||row.Input?.IsEnabled!=true)return;if(pendingCommand is not null)return;
        if(row.Input is CheckBox toggle){if(action is ControlCenterNavigation.Accept or ControlCenterNavigation.Left or ControlCenterNavigation.Right)toggle.IsChecked=action==ControlCenterNavigation.Left?false:action==ControlCenterNavigation.Right?true:toggle.IsChecked!=true;}
        else if(row.Input is ComboBox choice&&action==ControlCenterNavigation.Accept){editingChoice=choice;ConsoleChoiceInteraction.Attach(choice).Open();}
        else if(row.Input is Slider slider&&action is ControlCenterNavigation.Left or ControlCenterNavigation.Right)slider.Value=Math.Clamp(slider.Value+(action==ControlCenterNavigation.Left?-5:5),slider.Minimum,slider.Maximum);
    }
    private void FocusRow(){if(hzConfirmationFocused&&hzConfirm?.Visibility==Visibility.Visible){hzConfirm.BorderBrush=Brush(hzConfirmSelected?"ConsoleVisualFocusBrush":"ConsoleVisualBorderBrush");hzRevert!.BorderBrush=Brush(hzConfirmSelected?"ConsoleVisualBorderBrush":"ConsoleVisualFocusBrush");var button=hzConfirmSelected?hzConfirm:hzRevert;button.Focus();var confirmation=rows["frequency"].Row;confirmation.BringIntoView(new Rect(-3,-6,confirmation.ActualWidth+6,confirmation.ActualHeight+12));return;}var row=navigation[focusIndex];row.Focus();row.BringIntoView(new Rect(-3,-6,row.ActualWidth+6,row.ActualHeight+12));}
    private void OnKey(object sender,KeyEventArgs e)
    {
        ControlCenterNavigation? action=e.Key switch{Key.Up=>ControlCenterNavigation.Up,Key.Down=>ControlCenterNavigation.Down,Key.Left=>ControlCenterNavigation.Left,Key.Right=>ControlCenterNavigation.Right,Key.Escape=>ControlCenterNavigation.Back,Key.Enter or Key.Space=>ControlCenterNavigation.Accept,_=>null};
        if(action is not null){Navigate(action.Value);e.Handled=true;}
    }
    private void Heading(string title){var index=sections.Count;var caption=new TextBlock{FontSize=22,FontWeight=FontWeights.SemiBold,Foreground=Brush("ConsoleVisualTextPrimaryBrush"),VerticalAlignment=VerticalAlignment.Center};var header=new Border{Tag=$"section-{index}",Focusable=true,Style=(Style)FindResource("ControlCenterRow"),MinHeight=48,Padding=new(12,9,12,9),Margin=new(0,index==0?4:16,0,7),Child=caption};var content=new StackPanel{Margin=new(0,0,0,6)};QuickRows.Children.Add(header);QuickRows.Children.Add(content);sections.Add((header,content,caption,title));currentSection=content;header.MouseLeftButtonUp+=(_,e)=>{focusIndex=navigation.IndexOf(header);ExpandSection(index);e.Handled=true;};}
    private void ExpandSection(int index,bool force=false){var focused=navigation.Count>0?navigation[Math.Clamp(focusIndex,0,navigation.Count-1)]:null;expandedSection=!force&&expandedSection==index?-1:index;navigation.Clear();for(int i=0;i<sections.Count;i++){var section=sections[i];var open=i==expandedSection;section.Content.Visibility=open?Visibility.Visible:Visibility.Collapsed;section.Caption.Text=$"{(open?"▾":"▸")}  {section.Title}";navigation.Add(section.Header);if(open)navigation.AddRange(section.Content.Children.OfType<Border>());}focusIndex=focused is not null&&navigation.Contains(focused)?navigation.IndexOf(focused):index<0?0:navigation.IndexOf(sections[index].Header);if(IsLoaded){UpdateLayout();FocusRow();}}
    private int osdPosition=1;private static readonly string[] positions=["Superior izquierda","Superior derecha","Inferior izquierda","Inferior derecha"];
    private void UpdatePosition(){var row=rows["osd-position"];var choice=(ComboBox)row.Input!;if(!choice.IsDropDownOpen)choice.SelectedIndex=osdPosition;row.Value.Text="";}
    private Brush Brush(string key)=>(Brush)FindResource(key);
    private void BuildControls()
    {
        Heading("RENDIMIENTO / OSD");Toggle("osd","Overlay de rendimiento","Preferencias compartidas con Ajustes → OSD.");Toggle("fps","FPS","Dato real cuando esté disponible.");Toggle("frametime","Frametime","Tiempo por fotograma cuando esté disponible.");Toggle("gpu","GPU / Uso GPU","El OSD existente utiliza una única opción.");Toggle("gpu-temperature","Temperatura GPU","Sensor real del adaptador activo.");Toggle("cpu","CPU / Uso CPU","El OSD existente utiliza una única opción.");Toggle("cpu-temperature","Temperatura CPU","Solo con sensor fiable disponible.");Toggle("ram","RAM","Memoria física en uso.");Toggle("vram","VRAM","Memoria gráfica cuando esté disponible.");Choice("osd-position","Posición del OSD","Se aplica al instante.");Range("osd-size","Tamaño del OSD","Tamaño compartido con Ajustes → OSD.");var osdSize=(Slider)rows["osd-size"].Input!;osdSize.Minimum=75;osdSize.Maximum=150;
        Heading("AUDIO");Range("windows-volume","Volumen maestro de Windows","Dispositivo de salida predeterminado.");Toggle("windows-mute","Silenciar Windows","Salida predeterminada de Windows.");
        Heading("RENDIMIENTO DEL JUEGO");PerformanceChoice("system-profile","Perfil del sistema","Solo esta sesión; restaura el perfil anterior.",new[]{"Equilibrado","Rendimiento"});PerformanceChoice("game-priority","Prioridad del juego","Solo este juego; restaura la prioridad anterior.",new[]{"Normal","Por encima de normal","Por debajo de normal","Alta","Baja"});RateChoice("frequency","Frecuencia de pantalla","Monitor del juego · reversión automática en 15 s.");
        Heading("DLSS 5");Toggle("dlss-enable","DLSS 5","");

    }
    private static readonly int[] fpsRates=[0,30,40,60,90,120,144,165,240,360];
    private Button? hzConfirm,hzRevert;private StackPanel? hzButtons;private bool hzConfirmationFocused,hzConfirmSelected;
    private void RateChoice(string key,string label,string help)
    {
        var choice=new ComboBox{Style=(Style)FindResource("ControlCenterChoice"),Width=230,Height=44,Focusable=false,IsTabStop=false,IsEnabled=false};AddRow(key,label,help,choice);rows[key].Value.TextWrapping=TextWrapping.Wrap;rows[key].Value.MaxWidth=250;
        ConsoleChoiceInteraction.Attach(choice,index=>{if(applying||index<0)return;var values=key=="fps-limit"?fpsRates:snapshot?.Rates?.Frequencies??[];if(choice.SelectedIndex<values.Length)Changed(key,values[choice.SelectedIndex].ToString(CultureInfo.InvariantCulture));});
        if(key=="frequency")
        {
            hzConfirm=new Button{Content="Confirmar",FontSize=16,Style=(Style)FindResource("ControlCenterHzButton"),Height=42,Width=102,Focusable=true,IsTabStop=false,Visibility=Visibility.Collapsed,Margin=new(0,4,0,0)};
            hzRevert=new Button{Content="Cancelar",FontSize=16,Style=(Style)FindResource("ControlCenterHzButton"),Height=42,Width=102,Focusable=true,IsTabStop=false,Margin=new(0,4,6,0)};hzButtons=new StackPanel{Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed};hzButtons.Children.Add(hzRevert);hzButtons.Children.Add(hzConfirm);((StackPanel)((Grid)choice.Parent).Parent).Children.Add(hzButtons);hzRevert.Click+=(_,_)=>Changed("frequency-revert","0");hzConfirm.Click+=(_,_)=>Changed("frequency-confirm","0");
        }
    }
    private void SetRates(GameRateSnapshot? state)
    {
        
        var hz=(ComboBox)rows["frequency"].Input!;var values=state?.Frequencies??[];var labels=values.Select(x=>x+" Hz").ToArray();if(!hz.Items.Cast<string>().SequenceEqual(labels))hz.ItemsSource=labels;hz.IsEnabled=values.Length>1;if(!hz.IsDropDownOpen)hz.SelectedIndex=state is null?-1:Array.IndexOf(values,state.Hz);rows["frequency"].Value.Text=state?.HzStatus??"No disponible · monitor sin confirmar";if(hzConfirm is not null){var confirming=state?.ConfirmHz==true;var newlyVisible=confirming&&hzConfirm.Visibility!=Visibility.Visible;hzConfirm.Visibility=confirming?Visibility.Visible:Visibility.Collapsed;hzButtons!.Visibility=hzConfirm.Visibility;if(!confirming)hzConfirmationFocused=false;else if(newlyVisible){focusIndex=navigation.IndexOf(rows["frequency"].Row);hzConfirmationFocused=true;hzConfirmSelected=false;FocusRow();}}
    }
    private void PerformanceChoice(string key,string label,string help,string[] options){var choice=new ComboBox{Style=(Style)FindResource("ControlCenterChoice"),Width=230,Height=44,Focusable=false,IsTabStop=false,IsEnabled=false,ItemsSource=options};AddRow(key,label,help,choice);ConsoleChoiceInteraction.Attach(choice,index=>Changed(key,index.ToString(CultureInfo.InvariantCulture)));}
    private void Choice(string key,string label,string help){var choice=new ComboBox{Style=(Style)FindResource("ControlCenterChoice"),Width=210,Height=42,Focusable=false,IsTabStop=false,ItemsSource=positions};AddRow(key,label,help,choice);ConsoleChoiceInteraction.Attach(choice,index=>{osdPosition=index;Changed(key,index.ToString(CultureInfo.InvariantCulture));});}
    private void Toggle(string key,string label,string help){var toggle=new CheckBox{Style=(Style)FindResource("ConsoleToggle"),IsEnabled=false,Focusable=false,IsTabStop=false};AddRow(key,label,help,toggle);toggle.Checked+=(_,_)=>Changed(key,"True");toggle.Unchecked+=(_,_)=>Changed(key,"False");}
    private void Range(string key,string label,string help){var slider=new Slider{Style=(Style)FindResource("ConsoleSettingsSlider"),Width=230,Minimum=0,Maximum=100,SmallChange=5,TickFrequency=5,IsSnapToTickEnabled=true,Focusable=false,IsTabStop=false,IsEnabled=false};AddRow(key,label,help,slider);slider.ValueChanged+=(_,_)=>Changed(key,Math.Round(slider.Value).ToString(CultureInfo.InvariantCulture));}
    private void Unavailable(string key,string label,string help,string kind)
    {
        Control? control=kind switch{"toggle"=>new CheckBox{Style=(Style)FindResource("ConsoleToggle")},"range"=>new Slider{Style=(Style)FindResource("ConsoleSettingsSlider"),Width=230},"choice"=>new ComboBox{Style=(Style)FindResource("ControlCenterChoice"),Width=230,Height=42},"button"=>new Button{Style=(Style)FindResource("ControlCenterButton"),Content="RESTAURAR",Width=230,Height=42},_=>null};
        if(control is ComboBox choice)choice.ItemsSource=key switch{"fps-limit"=>new[]{"Sin límite","30","40","60","90","120","144","Personalizado"},"system-profile"=>new[]{"Equilibrado","Rendimiento"},"game-priority"=>new[]{"Normal","Por encima de normal","Por debajo de normal","Alta","Baja"},_=>Array.Empty<string>()};
        if(control is not null){control.IsEnabled=false;control.Focusable=false;control.IsTabStop=false;}AddRow(key,label,help,control);
    }
    private void AddRow(string key,string label,string help,Control? control)
    {
        var row=new Border{Tag=key,Focusable=true,Style=(Style)FindResource("ControlCenterRow"),MinHeight=50,Padding=new(12,4,12,4),Margin=new(0,1,0,1)};
        var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,18,0)};text.Children.Add(new TextBlock{Text=label,FontSize=20,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.NoWrap,Foreground=Brush("ConsoleVisualTextPrimaryBrush")});var description=new TextBlock{Visibility=string.IsNullOrEmpty(help)?Visibility.Collapsed:Visibility.Visible,Text=help,ToolTip=help,FontSize=15,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(0,2,0,0),Foreground=Brush("ConsoleVisualTextSecondaryBrush")};text.Children.Add(description);grid.Children.Add(text);
        var right=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};var value=new StatusText{Text="",FontSize=15,TextWrapping=TextWrapping.Wrap,Foreground=Brush("ConsoleVisualTextSecondaryBrush")};if(control is null)right.Children.Add(value);if(control is not null){if(control is ComboBox)control.FontSize=19;control.MaxWidth=210;if(control.Width>210)control.Width=210;if(control is ComboBox combo){var box=new Grid{Width=210};box.Children.Add(combo);var placeholder=new TextBlock{TextTrimming=TextTrimming.CharacterEllipsis,FontSize=17,Padding=new(10,0,24,0),VerticalAlignment=VerticalAlignment.Center,Background=Brush("ConsoleVisualSurfaceStrongBrush"),Foreground=Brush("ConsoleVisualTextSecondaryBrush"),IsHitTestVisible=false};box.Children.Add(placeholder);right.Children.Add(box);void UpdatePlaceholder(){var show=!combo.IsEnabled||combo.SelectedIndex<0;placeholder.Text=value.Text;placeholder.ToolTip=value.Text;placeholder.Visibility=show&&!string.IsNullOrEmpty(value.Text)?Visibility.Visible:Visibility.Collapsed;combo.ToolTip=value.Text;}value.Updated=UpdatePlaceholder;combo.IsEnabledChanged+=(_,_)=>UpdatePlaceholder();combo.SelectionChanged+=(_,_)=>UpdatePlaceholder();}else if(control is CheckBox toggle){var box=new Grid{Width=210};toggle.HorizontalAlignment=HorizontalAlignment.Right;box.Children.Add(toggle);if(IsMetric(key)){value.FontSize=18;value.TextWrapping=TextWrapping.NoWrap;value.VerticalAlignment=VerticalAlignment.Center;value.HorizontalAlignment=HorizontalAlignment.Right;value.Margin=new(0,0,90,0);box.Children.Add(value);}var unavailableText=new TextBlock{Text="No disponible",FontSize=17,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};var unavailable=new Border{Height=42,CornerRadius=new(8),BorderThickness=new(1),BorderBrush=Brush("ConsoleVisualBorderBrush"),Background=Brush("ConsoleVisualSurfaceStrongBrush"),Child=unavailableText,Visibility=Visibility.Visible};box.Children.Add(unavailable);right.Children.Add(box);void UpdateToggle(){toggle.Visibility=toggle.IsEnabled?Visibility.Visible:Visibility.Collapsed;unavailable.Visibility=toggle.IsEnabled?Visibility.Collapsed:Visibility.Visible;var phase=value.Text.Split(" · ")[0];unavailableText.Text=phase is "Preparando…" or "Activando…" or "Desactivando…" or "Error"?phase:key is "gpu-temperature" or "cpu-temperature"?value.Text:"No disponible";box.ToolTip=value.Text;toggle.ToolTip=value.Text;unavailable.ToolTip=value.Text;}value.Updated=UpdateToggle;toggle.IsEnabledChanged+=(_,_)=>UpdateToggle();UpdateToggle();}else {right.Children.Add(control);if(control is Slider){right.Children.Add(value);value.TextAlignment=TextAlignment.Right;}else {value.Updated=()=>control.ToolTip=value.Text;}}}Grid.SetColumn(right,1);grid.Children.Add(right);row.Child=grid;currentSection!.Children.Add(row);rows[key]=(row,control,value,description);
        if(control is ComboBox choice)choice.DropDownClosed+=(_,_)=>{if(navigation.Contains(row)){focusIndex=navigation.IndexOf(row);FocusRow();}};
    }
    private sealed class StatusText:TextBlock{internal Action? Updated;static StatusText(){TextProperty.OverrideMetadata(typeof(StatusText),new FrameworkPropertyMetadata("",(_,e)=>((StatusText)_).Updated?.Invoke()));}}
    private static bool IsMetric(string key)=>key is "fps" or "frametime" or "cpu" or "gpu" or "ram" or "vram" or "gpu-temperature" or "cpu-temperature";
    private void SetMetric(string key,double? reading,string format,string unit,double maximum=double.MaxValue)
    {
        var row=rows[key];row.Value.Text=reading is {} value&&double.IsFinite(value)&&value>=0&&value<=maximum?value.ToString(format,CultureInfo.CurrentCulture)+unit:"—";
        row.Value.ToolTip=row.Value.Text=="—"?snapshot?.GameProcessId is null?"Sin juego activo":"Sin lectura disponible":row.Value.Text;
    }
    private void SetTemperature(string key,bool enabled,double? temperature){SetToggle(key,enabled,snapshot?.OwnMetrics==true);SetMetric(key,temperature,"0"," °C",150);}
    private void SetToggle(string key,bool value,bool available){var row=rows[key];if(row.Input is CheckBox toggle){toggle.IsEnabled=available;toggle.IsChecked=value;}row.Value.Text=available?(value?"Activado":"Desactivado"):"Se gestiona en RTSS";}
    private void SetNullableToggle(string key,bool? value){var row=rows[key];if(row.Input is CheckBox toggle){toggle.IsEnabled=value.HasValue;toggle.IsChecked=value;}row.Value.Text=value.HasValue?(value.Value?"Activado":"Desactivado"):"No disponible";}
    private void SetAudio(string key,int? value){var row=rows[key];if(row.Input is Slider slider){slider.IsEnabled=value.HasValue;if(value.HasValue)slider.Value=value.Value;}row.Value.Text=value.HasValue?$"{value} %":"No disponible";}
    private async void Changed(string key,string value)
    {
        if(applying||pendingCommand is not null)return;var context=snapshot;var row=rows[key is "frequency-confirm" or "frequency-revert"?"frequency":key];if(!IsMetric(key))row.Value.Text=key is "fps-limit" or "frequency" or "frequency-confirm" or "frequency-revert"?"Aplicando…":key=="osd-position"?"":key.EndsWith("volume")||key=="osd-size"?$"{value} %":value=="True"?"Activado":"Desactivado";
        var request=Guid.NewGuid().ToString("N");pendingCommand=request;
        if(key=="dlss-enable"){applying=true;try{((CheckBox)row.Input!).IsChecked=context?.DlssState==ControlCenterDlssState.Active;row.Input.IsEnabled=false;row.Value.Text=value=="False"?"Desactivando…":"Activando…";}finally{applying=false;}}
        try
        {
            if(key.StartsWith("windows-")||key is "game-volume" or "game-mute"){pendingAudio++;await audioChanges.WaitAsync();try{await Task.Run(()=>audio.Set(key,value,context?.GameProcessId,context?.GameProcessStart));}finally{pendingAudio--;audioChanges.Release();}await RefreshAudioAsync();}
            else if(command is not null){await command(new(key,value,request));if(key is "system-profile" or "game-priority")QuickStatus.Text="Aplicado durante esta sesión";}else throw new InvalidOperationException("No disponible");QuickStatus.Text=snapshot?.PerformanceError??"";
        }
        // This is an event handler: anything left unhandled here ends the process that listens to the Xbox button.
        catch(Exception ex){pendingCommand=null;if(snapshot is{} original)SetQuickSnapshot(original);QuickStatus.Text=ex.Message;await RefreshAudioAsync();}
        finally{pendingCommand=null;}
    }
}
