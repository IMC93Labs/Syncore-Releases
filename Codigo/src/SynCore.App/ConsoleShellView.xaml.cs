using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using SynCore.App.Services;

namespace SynCore.App;

public partial class ConsoleShellView : UserControl
{
    public event Action<int>? CopiesTabActivated;
    private void CopiesTab_Click(object sender,RoutedEventArgs e)=>CopiesTabActivated?.Invoke(ReferenceEquals(sender,ErrorsFilterButton)?1:0);
    private int editingSettingIndex=-1;
    private int settingsCategoryIndex=-1;
    private string? editingChoiceOriginal;private ComboBox? settingChoice;
    private void SettingChoice_Loaded(object sender,RoutedEventArgs e)
    {
        if(sender is not ComboBox combo)return;
        if(combo.Tag is true)return;combo.Tag=true;ConsoleChoiceInteraction.Attach(combo);
        combo.DropDownClosed+=(_,_)=>{if(settingChoice!=combo)return;var index=editingSettingIndex;settingChoice=null;editingSettingIndex=-1;editingChoiceOriginal=null;Dispatcher.BeginInvoke(()=>FocusListItem(SettingsOptionsList,index));};
    }
    private ConsoleShellViewModel? backgroundMotionViewModel;
    private ImageSource? presentedBackground;
    private int backgroundTransition;
    private AnimationClock? scraperScrollClock;
    private bool cloudSettingsLayout;
    private ControlTemplate? originalSettingsTemplate;
    private void ApplyCloudSettingsLayout()
    {
        var cloud=DataContext is ConsoleShellViewModel {IsScraperSettings:true};if(cloud==cloudSettingsLayout)return;
        cloudSettingsLayout=cloud;var content=(StackPanel)ConsoleScrapersPanel.Content;
        if(cloud){originalSettingsTemplate=SettingsOptionsList.Template;SettingsBody.Children.Remove(SettingsOptionsBorder);content.Children.Insert(0,SettingsOptionsBorder);SettingsOptionsBorder.Margin=new Thickness(0,0,0,24);SettingsOptionsList.Template=(ControlTemplate)FindResource("CloudSettingsOptionsTemplate");}
        else{content.Children.Remove(SettingsOptionsBorder);SettingsBody.Children.Add(SettingsOptionsBorder);SettingsOptionsBorder.Margin=new Thickness(0,0,24,8);SettingsOptionsList.Template=originalSettingsTemplate;}
    }
    public bool ReturnToSettingsCategory(ConsoleFullNavigation navigation,ConsoleShellViewModel model)
    {
        if(navigation.Surface is not (ConsoleNavigationSurface.SettingsOptions or ConsoleNavigationSurface.SettingsActions))return false;
        HandleSettingEditor(ConsoleAction.Back,navigation,model);CloseSettingEditor();if(model.IsScraperSettings)CloseScraperProvider();scraperScrollClock?.Controller?.Remove();scraperScrollClock=null;
        navigation.Restore(ConsoleNavigationSurface.SettingsTabs,Array.IndexOf(model.SettingsCategories.ToArray(),model.SelectedSettingsCategory));ApplySecondaryFocus(navigation,model);return true;
    }
    public ConsoleShellView()
    {
        InitializeComponent();ConsoleThemeService.ApplyControlPanel(SettingsOverlayContent.Resources);Loaded+=(_,_)=>AttachBackgroundMotion(DataContext as ConsoleShellViewModel);Unloaded+=(_,_)=>DetachBackgroundMotion();DataContextChanged+=(_,args)=>AttachBackgroundMotion(args.NewValue as ConsoleShellViewModel);
        QuickMenuScroller.RequestBringIntoView+=(_,args)=>{if(DataContext is ConsoleShellViewModel {IsControllerInput:true})args.Handled=true;};
        ConsoleScrapersPanel.RequestBringIntoView+=(_,args)=>{if(DataContext is ConsoleShellViewModel {IsControllerInput:true})args.Handled=true;};
        SettingsOptionsList.GotKeyboardFocus+=(_,args)=>{if(cloudSettingsLayout){var control=args.NewFocus as DependencyObject;while(control is not null&&control is not ListBoxItem)control=VisualTreeHelper.GetParent(control);if(control is Control row)EnsureScraperVisible(row);}};
        ConsoleScraperSettings.ConsoleKeyEditRequested+=field=>TextEntryRequested?.Invoke(field);ConsoleScraperSettings.Loaded+=(_,_)=>Dispatcher.BeginInvoke(PrepareConsoleScrapers);ConsoleScraperSettings.AddHandler(Expander.ExpandedEvent,new RoutedEventHandler((_,_)=>Dispatcher.BeginInvoke(PrepareConsoleScrapers)));
    }
    private void PrepareConsoleScrapers()
    {
        ConsoleScraperSettings.UseConsolePresentation();ConsoleScraperSettings.ApplyTemplate();foreach(var expander in FindVisualChildren<Expander>(ConsoleScraperSettings))expander.ApplyTemplate();
        foreach(var text in FindVisualChildren<TextBlock>(ConsoleScraperSettings)){text.FontSize=(text.Text is "Steam" or "TheGamesDB" or "SteamGridDB"||text.Name=="ConsoleCredentialSyncLabel")?24:20;text.TextWrapping=TextWrapping.Wrap;}
        foreach(var control in FindInteractiveControls(ConsoleScraperSettings)){control.FontSize=20;if(control is Button or TextBox or PasswordBox)control.MinHeight=48;if(control is Button button)button.Style=(Style)FindResource("ConsoleEditorRowButton");else if(control is TextBox)control.Style=(Style)FindResource("ConsoleScraperTextBox");else if(control is PasswordBox)control.Style=(Style)FindResource("ConsoleScraperPasswordBox");else if(control is CheckBox)control.Style=(Style)FindResource("ConsoleToggle");}
    }
    public ListBox Carousel=>GameCarousel;
    public TextBox? SearchInput=>null;
    public bool IsCarouselFocused=>GameCarousel.IsKeyboardFocusWithin;
    public bool IsActionsFocused=>GameDetailsPanel.IsKeyboardFocusWithin;
    public bool IsGameActionsFocused=>GameActionsOverlay.IsKeyboardFocusWithin;
    public bool IsQuickMenuFocused=>QuickMenuOverlay.IsKeyboardFocusWithin;
    public double QuickMenuVerticalOffset=>QuickMenuScroller.VerticalOffset;
    public bool IsGameDetailsPanelVisible=>GameDetailsPanel.Visibility==Visibility.Visible;
    public int DetailsActionCount=>FindVisualChildren<Button>(DetailsActions).Count(value=>value.IsVisible&&value.IsEnabled);
    public int CopiesFilterActionCount=>2;
    public int GameActionCount=>GameActionButtons().Count(value=>value.IsEnabled);
    public int CopiesItemCount=>CopiesList.Items.Count;
    public double CopiesTechnicalOffset=>CopiesTechnicalScroll.VerticalOffset;
    public void SelectCopiesItem(int index)
    {
        if(CopiesList.Items.Count==0)return;
        CopiesList.SelectedIndex=Math.Clamp(index,0,CopiesList.Items.Count-1);
        CopiesList.ScrollIntoView(CopiesList.SelectedItem);
    }
    public void ScrollCopiesTechnical(int direction)
    {
        CopiesTechnicalScroll.ScrollToVerticalOffset(Math.Clamp(CopiesTechnicalScroll.VerticalOffset+direction*CopiesTechnicalScroll.ViewportHeight*.8,0,CopiesTechnicalScroll.ScrollableHeight));
        CopiesTechnicalScroll.Focus();
    }
    public int CopiesDetailsActionCount=>FindVisualChildren<Button>(CopiesDetailsActions).Count(value=>value.IsVisible&&value.IsEnabled);
    public int SearchKeyCount=>FindVisualChildren<Button>(SearchKeyboard).Count(value=>value.Visibility==Visibility.Visible);
    public int SearchResultCount=>SearchList.Items.Count;
    private DependencyObject SettingsActionsRoot=>DataContext is ConsoleShellViewModel model&&model.IsScraperSettings?ConsoleScraperSettings:SettingsContextPanel;
    public void SyncScraperFocus(ConsoleFullNavigation navigation)
    {
        var controls=ConsoleScraperSettings.ConsoleNavigationControls.ToArray();var index=Array.FindLastIndex(controls,control=>control.IsKeyboardFocusWithin);if(index>=0)navigation.Restore(ConsoleNavigationSurface.SettingsActions,index);
    }
    public Control ScraperReturnTarget(Control field)=>ConsoleScraperSettings.KeyReturnTarget(field);
    public bool CloseScraperProvider()=>ConsoleScraperSettings.CloseConsoleProvider();
    public void FocusScraper(int index){PrepareConsoleScrapers();ConsoleScrapersPanel.UpdateLayout();var controls=ConsoleScraperSettings.ConsoleNavigationControls;if(controls.Count==0)return;var control=controls[Math.Clamp(index,0,controls.Count-1)];control.Focus();EnsureScraperVisible(control);}
    public bool HandleScraperAction(ConsoleAction action,ConsoleFullNavigation navigation)
    {
        if(navigation.Surface==ConsoleNavigationSurface.SettingsOptions)
        {
            if(action==ConsoleAction.Up&&navigation.Index==0){scraperScrollClock?.Controller?.Remove();scraperScrollClock=null;ConsoleScrapersPanel.ScrollToTop();return true;}
            if(action==ConsoleAction.Back&&DataContext is ConsoleShellViewModel model){navigation.Restore(ConsoleNavigationSurface.SettingsTabs,Array.IndexOf(model.SettingsCategories.ToArray(),model.SelectedSettingsCategory));ApplySecondaryFocus(navigation,model);return true;}
            if(action is ConsoleAction.Left or ConsoleAction.Right)return true;
        }
        if(navigation.Surface!=ConsoleNavigationSurface.SettingsActions)return false;
        SyncScraperFocus(navigation);
        if(action==ConsoleAction.Accept){var controls=ConsoleScraperSettings.ConsoleNavigationControls;var control=controls[Math.Clamp(navigation.Index,0,controls.Count-1)];if(control is Expander expander){expander.IsExpanded=true;navigation.Restore(ConsoleNavigationSurface.SettingsActions,0);FocusScraper(0);}else if(control is Button button)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));else if(control is CheckBox check){check.IsChecked=check.IsChecked!=true;check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}return true;}
        if(action is ConsoleAction.Up or ConsoleAction.Down){if(action==ConsoleAction.Up&&navigation.Index==0&&!ConsoleScraperSettings.ConsoleNavigationControls.OfType<Button>().Any(button=>button.Content?.ToString()=="Editar clave")){navigation.Restore(ConsoleNavigationSurface.SettingsOptions,Math.Max(0,SettingsOptionsList.Items.Count-1));FocusListItem(SettingsOptionsList,navigation.Index);return true;}navigation.SetIndex(navigation.Index+(action==ConsoleAction.Down?1:-1),SettingsActionCount);FocusScraper(navigation.Index);return true;}
        return action is ConsoleAction.Left or ConsoleAction.Right;
    }
    public int SettingsActionCount=>DataContext is ConsoleShellViewModel {IsScraperSettings:true}?ConsoleScraperSettings.ConsoleNavigationControls.Count:FindInteractiveControls(SettingsActionsRoot).Count(value=>value.IsVisible&&value.IsEnabled);
    public int CloudActionCount=>FindVisualChildren<Button>(CloudPanel).Count(value=>value.Visibility==Visibility.Visible);
    public int QuickMenuActionCount=>FindInteractiveControls(QuickMenuOverlay).Count(value=>value.IsVisible&&value.IsEnabled);
    public int ActivityItemCount=>ActivityList.Items.Count;

    private void AttachBackgroundMotion(ConsoleShellViewModel? viewModel)
    {
        ApplyCloudSettingsLayout();
        if(ReferenceEquals(backgroundMotionViewModel,viewModel)){ApplyBackgroundMotion();return;}
        if(backgroundMotionViewModel is not null)backgroundMotionViewModel.PropertyChanged-=BackgroundMotionPropertyChanged;
        backgroundMotionViewModel=viewModel;if(backgroundMotionViewModel is not null)backgroundMotionViewModel.PropertyChanged+=BackgroundMotionPropertyChanged;UpdateBackground();ApplyBackgroundMotion();Dispatcher.BeginInvoke(UpdateFocusedCoverScale);
    }

    private void DetachBackgroundMotion()
    {
        scraperScrollClock?.Controller?.Remove();scraperScrollClock=null;
        if(backgroundMotionViewModel is not null)backgroundMotionViewModel.PropertyChanged-=BackgroundMotionPropertyChanged;backgroundMotionViewModel=null;StopBackgroundMotion();backgroundTransition++;OutgoingBackground.BeginAnimation(OpacityProperty,null);OutgoingBackground.Source=null;presentedBackground=null;
    }

    private void BackgroundMotionPropertyChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args)
    {
        if(args.PropertyName==nameof(ConsoleShellViewModel.IsScraperSettings))ApplyCloudSettingsLayout();
        if(args.PropertyName==nameof(ConsoleShellViewModel.IsScraperSettings)&&backgroundMotionViewModel?.IsScraperSettings!=true){scraperScrollClock?.Controller?.Remove();scraperScrollClock=null;}
        if(args.PropertyName==nameof(ConsoleShellViewModel.BackgroundPath))UpdateBackground();
        if(args.PropertyName is nameof(ConsoleShellViewModel.FocusedCoverScale) or nameof(ConsoleShellViewModel.IsGameCardExpanded) or nameof(ConsoleShellViewModel.IsSideCarousel))Dispatcher.BeginInvoke(UpdateFocusedCoverScale);
        if(args.PropertyName is nameof(ConsoleShellViewModel.EffectiveBackgroundMotion) or nameof(ConsoleShellViewModel.BackgroundMotionSpeed) or nameof(ConsoleShellViewModel.BackgroundPath))ApplyBackgroundMotion();
        if(args.PropertyName is nameof(ConsoleShellViewModel.IsSettings) or nameof(ConsoleShellViewModel.IsQuickMenu) or nameof(ConsoleShellViewModel.IsGameActionsOpen) or nameof(ConsoleShellViewModel.IsCloudPanelOpen))Dispatcher.BeginInvoke(()=>ApplyTransientSurface(args.PropertyName));
        if(args.PropertyName==nameof(ConsoleShellViewModel.ReducedAnimations)&&backgroundMotionViewModel?.ReducedAnimations==true){CompleteTransientMotion();CompleteBackgroundTransition(backgroundTransition);}
    }

    private void UpdateBackground()
    {
        if(backgroundMotionViewModel is null)return;
        var source=backgroundMotionViewModel.BackgroundPath;if(ReferenceEquals(source,presentedBackground))return;
        var generation=++backgroundTransition;
        var previous=backgroundMotionViewModel.ReducedAnimations?null:presentedBackground;
        OutgoingBackground.Stretch=previous is not null&&ConsoleBackgroundImageService.PresentationFor(previous)==ConsoleBackgroundPresentationMode.AmbientFit?Stretch.Uniform:Stretch.UniformToFill;
        OutgoingBackground.BeginAnimation(OpacityProperty,null);OutgoingBackground.Source=previous;OutgoingBackground.Opacity=previous is null?0:1;
        presentedBackground=source;FullscreenCoverArtwork.Source=source;AmbientBackground.Source=source;AmbientMainArtwork.Source=source;
        if(previous is null)return;
        var fade=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(180)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
        fade.Completed+=(_,_)=>CompleteBackgroundTransition(generation);
        OutgoingBackground.Opacity=0;OutgoingBackground.BeginAnimation(OpacityProperty,fade,HandoffBehavior.SnapshotAndReplace);
        _=ReleaseBackgroundSnapshotAsync(generation);
    }
    private void CompleteBackgroundTransition(int generation){if(generation!=backgroundTransition)return;OutgoingBackground.BeginAnimation(OpacityProperty,null);OutgoingBackground.Source=null;OutgoingBackground.Opacity=0;}
    private async Task ReleaseBackgroundSnapshotAsync(int generation){await Task.Delay(220);CompleteBackgroundTransition(generation);}

    private void ApplyTransientSurface(string? property)
    {
        if(backgroundMotionViewModel is null)return;var reduced=backgroundMotionViewModel.ReducedAnimations;
        if(property==nameof(ConsoleShellViewModel.IsSettings))PresentBound(SettingsOverlayContent,null,backgroundMotionViewModel.IsSettings,reduced);
        else if(property==nameof(ConsoleShellViewModel.IsQuickMenu))PresentBound(QuickMenuOverlay,QuickMenuPanel,backgroundMotionViewModel.IsQuickMenu,reduced);
        else if(property==nameof(ConsoleShellViewModel.IsGameActionsOpen))PresentBound(GameActionsOverlay,GameActionsPanel,backgroundMotionViewModel.IsGameActionsOpen,reduced);
        else if(property==nameof(ConsoleShellViewModel.IsCloudPanelOpen))PresentBound(CloudPanel,CloudPanel,backgroundMotionViewModel.IsCloudPanelOpen,reduced);
    }

    private static void PresentBound(FrameworkElement surface,FrameworkElement? panel,bool visible,bool reduced){if(visible)ConsoleUiMotion.Show(surface,panel,reduced);else ConsoleUiMotion.Collapse(surface,panel);}
    private void CompleteTransientMotion(){foreach(var value in new FrameworkElement[]{SettingsOverlayContent,QuickMenuOverlay,GameActionsOverlay,CloudPanel,SettingsBody})ConsoleUiMotion.Complete(value);}

    private void ApplyBackgroundMotion()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(ApplyBackgroundMotion);return;}StopBackgroundMotion();if(!IsLoaded||backgroundMotionViewModel is null)return;
        var profile=ConsoleBackgroundMotionProfile.From(backgroundMotionViewModel.Preferences);if(profile.Kind==ConsoleBackgroundMotionKind.Static)return;
        var easing=new SineEase{EasingMode=EasingMode.EaseInOut};
        if(profile.Kind==ConsoleBackgroundMotionKind.SlowZoom)
        {
            Begin(BackgroundMotionScale,ScaleTransform.ScaleXProperty,new DoubleAnimation(1,profile.Scale,profile.Duration){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=easing});
            Begin(BackgroundMotionScale,ScaleTransform.ScaleYProperty,new DoubleAnimation(1,profile.Scale,profile.Duration){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=easing});
            return;
        }
        BackgroundMotionScale.ScaleX=BackgroundMotionScale.ScaleY=profile.Scale;
        var width=MainArtwork.ActualWidth>0?MainArtwork.ActualWidth:DesignSurface.Width;var height=MainArtwork.ActualHeight>0?MainArtwork.ActualHeight:DesignSurface.Height;
        Begin(BackgroundMotionTranslate,TranslateTransform.XProperty,new DoubleAnimation(0,width*profile.OffsetXRatio,profile.Duration){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=easing});
        Begin(BackgroundMotionTranslate,TranslateTransform.YProperty,new DoubleAnimation(0,height*profile.OffsetYRatio,profile.Duration){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=easing});
    }

    private static void Begin(Animatable target,DependencyProperty property,AnimationTimeline animation){animation.Freeze();target.BeginAnimation(property,animation,HandoffBehavior.SnapshotAndReplace);}
    private void StopBackgroundMotion(){BackgroundMotionScale.BeginAnimation(ScaleTransform.ScaleXProperty,null);BackgroundMotionScale.BeginAnimation(ScaleTransform.ScaleYProperty,null);BackgroundMotionTranslate.BeginAnimation(TranslateTransform.XProperty,null);BackgroundMotionTranslate.BeginAnimation(TranslateTransform.YProperty,null);BackgroundMotionScale.ScaleX=BackgroundMotionScale.ScaleY=1;BackgroundMotionTranslate.X=BackgroundMotionTranslate.Y=0;}

    public void FocusCurrentView(ConsoleShellViewModel viewModel)
    {
        Dispatcher.BeginInvoke(()=>{
            if(viewModel.IsLibrary){viewModel.SetFocus(Services.FocusedConsoleElement.GameCarousel);ApplyFocus(viewModel);}
            else if(viewModel.IsSearch)SearchList.Focus();
            else if(viewModel.IsSettings)SettingsCategoryList.Focus();
            else MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
        },System.Windows.Threading.DispatcherPriority.Input);
    }
    public void FocusCarousel(){GameCarousel.Focus();if(GameCarousel.SelectedItem is not null)GameCarousel.ScrollIntoView(GameCarousel.SelectedItem);}
    internal event Action? AddGameRequested;
    private void QuickAddGame_Click(object sender,RoutedEventArgs e)=>AddGameRequested?.Invoke();
    public void FocusActions()=>GameDetailsPanel.PrimaryAction.Focus();
    public void FocusTop()=>TopBar.CloudButton.Focus();

    private void SettingsCategoryList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(SettingsCategoryList.SelectedItem is null)return;var previous=settingsCategoryIndex;settingsCategoryIndex=SettingsCategoryList.SelectedIndex;ConsoleUiMotion.Crossfade(SettingsBody,backgroundMotionViewModel?.ReducedAnimations==true,previous<0?0:Math.Sign(settingsCategoryIndex-previous));
        Dispatcher.BeginInvoke(()=>SettingsCategoryList.ScrollIntoView(SettingsCategoryList.SelectedItem),System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void ApplyFocus(ConsoleShellViewModel viewModel)
    {
        switch(viewModel.FocusedConsoleElement)
        {
            case Services.FocusedConsoleElement.TopCloud:TopBar.CloudButton.Focus();break;
            case Services.FocusedConsoleElement.TopControllers:TopBar.ControllersButton.Focus();break;
            case Services.FocusedConsoleElement.TopSettings:TopBar.SettingsButton.Focus();break;
            case Services.FocusedConsoleElement.GameCarousel:FocusCarousel();break;
            case Services.FocusedConsoleElement.ActionPlay:GameDetailsPanel.PlayAction.Focus();break;
            case Services.FocusedConsoleElement.ActionMore:GameDetailsPanel.MoreAction.Focus();break;
        }
    }

    public void FocusGameAction(int index)=>Dispatcher.BeginInvoke(()=>FocusGameActionCore(index),System.Windows.Threading.DispatcherPriority.Input);
    public bool ActivateGameAction(int index)
    {
        var buttons=GameActionButtons().Where(value=>value.IsEnabled).ToArray();if(buttons.Length==0)return false;
        return ActivateButton(buttons[Math.Clamp(index,0,buttons.Length-1)]);
    }

    public void ApplySecondaryFocus(ConsoleFullNavigation navigation,ConsoleShellViewModel viewModel)
    {
        if(navigation.Surface!=ConsoleNavigationSurface.SettingsOptions)CloseSettingEditor();
        var requestedSurface=navigation.Surface;
        var requestedIndex=navigation.Index;
        if(requestedSurface==ConsoleNavigationSurface.SettingsActions&&viewModel.IsScraperSettings){FocusScraper(requestedIndex);return;}
        Dispatcher.BeginInvoke(()=>{
            if(navigation.Surface!=requestedSurface||navigation.Index!=requestedIndex)return;
            switch(requestedSurface)
            {
                case ConsoleNavigationSurface.DetailsActions:FocusButton(DetailsActions,navigation.Index);break;
                case ConsoleNavigationSurface.CopiesFilters:(requestedIndex==0?CopiesFilterButton:ErrorsFilterButton).Focus();break;
                case ConsoleNavigationSurface.CopiesCheck:FocusButton(CopiesHeaderActions,navigation.Index);break;
                case ConsoleNavigationSurface.CopiesList:FocusListItem(CopiesList,requestedIndex);break;
                case ConsoleNavigationSurface.CopiesDetails:FocusButton(CopiesDetailsActions,requestedIndex);break;
                case ConsoleNavigationSurface.CopiesTechnical:CopiesTechnicalScroll.Focus();break;
                case ConsoleNavigationSurface.CopiesBack:CopiesBackButton.Focus();break;
                case ConsoleNavigationSurface.SearchKeyboard:FocusButton(SearchKeyboard,navigation.Index);break;
                case ConsoleNavigationSurface.SearchResults:FocusListItem(SearchList,navigation.Index);break;
                case ConsoleNavigationSurface.SettingsTabs:
                    SettingsOptionsList.SelectedIndex=-1;
                    if(SettingsCategoryList.Items.Count>0){SettingsCategoryList.SelectedIndex=Math.Clamp(navigation.Index,0,SettingsCategoryList.Items.Count-1);FocusListItem(SettingsCategoryList,SettingsCategoryList.SelectedIndex);}
                    break;
                case ConsoleNavigationSurface.SettingsOptions:FocusListItem(SettingsOptionsList,navigation.Index);break;
                case ConsoleNavigationSurface.SettingsActions:FocusControl(SettingsActionsRoot,navigation.Index);break;
                case ConsoleNavigationSurface.CloudActions:FocusButton(CloudPanel,navigation.Index);break;
                case ConsoleNavigationSurface.QuickMenu:FocusQuickMenuControl(navigation.Index);break;
                case ConsoleNavigationSurface.ActivityList:FocusListItem(ActivityList,navigation.Index);break;
            }
        },System.Windows.Threading.DispatcherPriority.Input);
    }

    public bool ActivateSecondary(ConsoleFullNavigation navigation,ConsoleShellViewModel viewModel)
    {
        switch(navigation.Surface)
        {
            case ConsoleNavigationSurface.DetailsActions:
                return ClickButton(DetailsActions,navigation.Index);
            case ConsoleNavigationSurface.CopiesFilters:
                return ActivateButton(navigation.Index==0?CopiesFilterButton:ErrorsFilterButton);
            case ConsoleNavigationSurface.CopiesCheck:return ClickButton(CopiesHeaderActions,navigation.Index);
            case ConsoleNavigationSurface.CopiesList:
                if(CopiesList.Items.Count==0)return false;
                CopiesList.SelectedIndex=Math.Clamp(navigation.Index,0,CopiesList.Items.Count-1);
                navigation.Restore(ConsoleNavigationSurface.CopiesDetails,0);ApplySecondaryFocus(navigation,viewModel);return true;
            case ConsoleNavigationSurface.CopiesDetails:return ClickButton(CopiesDetailsActions,navigation.Index);
            case ConsoleNavigationSurface.CopiesBack:return ActivateButton(CopiesBackButton);
            case ConsoleNavigationSurface.SearchKeyboard:return ClickButton(SearchKeyboard,navigation.Index);
            case ConsoleNavigationSurface.SearchResults:
                if(SearchList.Items.Count==0)return false;SearchList.SelectedIndex=Math.Clamp(navigation.Index,0,SearchList.Items.Count-1);viewModel.Open(ConsoleView.Details);return true;
            case ConsoleNavigationSurface.SettingsTabs:
                if(viewModel.CurrentSettings.Count==0)return false;navigation.Restore(ConsoleNavigationSurface.SettingsOptions,0);ApplySecondaryFocus(navigation,viewModel);return true;
            case ConsoleNavigationSurface.SettingsOptions:return ActivateSettingControl(navigation.Index,viewModel);
            case ConsoleNavigationSurface.SettingsActions:return ActivateControl(SettingsActionsRoot,navigation.Index);
            case ConsoleNavigationSurface.CloudActions:return ClickButton(CloudPanel,navigation.Index);
            case ConsoleNavigationSurface.QuickMenu:return ActivateControl(QuickMenuOverlay,navigation.Index);
            default:return false;
        }
    }

    public bool HandleSettingEditor(ConsoleAction action,ConsoleFullNavigation navigation,ConsoleShellViewModel viewModel)
    {
        if(editingSettingIndex<0||navigation.Surface!=ConsoleNavigationSurface.SettingsOptions)return false;
        var item=viewModel.CurrentSettings[editingSettingIndex];
        if(action==ConsoleAction.Back)
        {
            if(item.IsChoice&&settingChoice is not null)ConsoleChoiceInteraction.Attach(settingChoice).Cancel();
            CloseSettingEditor();FocusListItem(SettingsOptionsList,navigation.Index);return true;
        }
        if(action==ConsoleAction.Accept){if(settingChoice is not null)ConsoleChoiceInteraction.Attach(settingChoice).Commit();CloseSettingEditor();FocusListItem(SettingsOptionsList,navigation.Index);return true;}
        if(item.IsChoice&&action is ConsoleAction.Up or ConsoleAction.Down){if(settingChoice is not null)ConsoleChoiceInteraction.Attach(settingChoice).Move(action==ConsoleAction.Up?-1:1);return true;}
        if(item.IsRange&&action is ConsoleAction.Left or ConsoleAction.Right){viewModel.AdjustSetting(editingSettingIndex,action==ConsoleAction.Left?-1:1);return true;}
        return action is ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.NextPage or ConsoleAction.PreviousPage;
    }

    public bool AdjustSecondary(ConsoleFullNavigation navigation,int direction)
    {
        if(navigation.Surface!=ConsoleNavigationSurface.QuickMenu)return false;
        var controls=FindInteractiveControls(QuickMenuOverlay).Where(value=>value.IsVisible&&value.IsEnabled).ToArray();
        if(controls.Length==0)return false;var control=controls[Math.Clamp(navigation.Index,0,controls.Length-1)];
        switch(control)
        {
            case Slider slider:slider.Value=Math.Clamp(slider.Value+Math.Sign(direction)*5,slider.Minimum,slider.Maximum);return true;
            default:return false;
        }
    }

    private static bool ClickButton(DependencyObject root,int index)
    {
        var buttons=FindVisualChildren<Button>(root).Where(value=>value.Visibility==Visibility.Visible&&value.IsEnabled).ToArray();if(buttons.Length==0)return false;
        return ActivateButton(buttons[Math.Clamp(index,0,buttons.Length-1)]);
    }
    private static void FocusButton(DependencyObject root,int index)
    {
        var buttons=FindVisualChildren<Button>(root).Where(value=>value.Visibility==Visibility.Visible&&value.IsEnabled).ToArray();if(buttons.Length>0)buttons[Math.Clamp(index,0,buttons.Length-1)].Focus();
    }
    private Button[] GameActionButtons()=>[GameActionEditButton,GameActionHideButton,GameActionRemoveButton];
    private void FocusGameActionCore(int index)
    {
        var buttons=GameActionButtons().Where(value=>value.IsEnabled).ToArray();if(buttons.Length>0)buttons[Math.Clamp(index,0,buttons.Length-1)].Focus();
    }
    private void FocusControl(DependencyObject root,int index)
    {
        var controls=FindInteractiveControls(root).Where(value=>value.IsVisible&&value.IsEnabled).ToArray();
        if(controls.Length>0)
        {
            var control=controls[Math.Clamp(index,0,controls.Length-1)];if(control is Expander)control.Focusable=true;control.Focus();
            if(ReferenceEquals(root,ConsoleScraperSettings)){EnsureScraperVisible(control);Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(control,Keyboard.FocusedElement))EnsureScraperVisible(control);},System.Windows.Threading.DispatcherPriority.Loaded);}
            else control.BringIntoView();
        }
    }
    private void EnsureScraperVisible(FrameworkElement control,ScrollViewer? viewport=null)
    {
        var panel=viewport??ConsoleScrapersPanel;
        panel.UpdateLayout();FrameworkElement target=control;
        if(control is Expander expander&&expander.Template.FindName("HeaderToggle",expander) is FrameworkElement header)target=header;
        var top=target.TranslatePoint(new Point(),panel).Y;var bottom=top+target.ActualHeight;var height=panel.ViewportHeight;var offset=panel.VerticalOffset;
        if(top<10)offset+=top-10;else if(bottom>height-10)offset+=bottom-height+10;
        var targetOffset=Math.Clamp(offset,0,panel.ScrollableHeight);
        var presenter=FindVisualChildren<ScrollContentPresenter>(panel).FirstOrDefault(value=>ReferenceEquals(value.ScrollOwner,panel));
        scraperScrollClock?.Controller?.Remove();scraperScrollClock=null;
        if(presenter is not IScrollInfo scroll){panel.ScrollToVerticalOffset(targetOffset);return;}
        var start=panel.VerticalOffset;
        if(DataContext is ConsoleShellViewModel {ReducedAnimations:false}&&Math.Abs(start-targetOffset)>1)
        {
            var animation=new DoubleAnimation(start,targetOffset,TimeSpan.FromMilliseconds(140)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            var clock=(AnimationClock)animation.CreateClock(true);scraperScrollClock=clock;
            clock.CurrentTimeInvalidated+=(_,_)=>{if(ReferenceEquals(scraperScrollClock,clock)){scroll.SetVerticalOffset(animation.GetCurrentValue(start,targetOffset,clock));panel.UpdateLayout();}};
            clock.Completed+=(_,_)=>{if(ReferenceEquals(scraperScrollClock,clock)){scroll.SetVerticalOffset(targetOffset);panel.UpdateLayout();scraperScrollClock=null;}clock.Controller?.Remove();};
            clock.Controller?.Begin();
        }
        else{scroll.SetVerticalOffset(targetOffset);panel.UpdateLayout();}
    }    private void FocusQuickMenuControl(int index)
    {
        var controls=FindInteractiveControls(QuickMenuOverlay).Where(value=>value.IsVisible&&value.IsEnabled).ToArray();if(controls.Length==0)return;
        var control=controls[Math.Clamp(index,0,controls.Length-1)];control.Focus();control.UpdateLayout();
        FrameworkElement target=control;DependencyObject? ancestor=VisualTreeHelper.GetParent(control);
        while(ancestor is not null&&!ReferenceEquals(ancestor,QuickMenuOverlay)){if(ancestor is Border row&&ReferenceEquals(row.Style,FindResource("QuickMenuFocusRow"))){target=row;break;}ancestor=VisualTreeHelper.GetParent(ancestor);}
        EnsureScraperVisible(target,QuickMenuScroller);
    }
    public event Action<Control>? TextEntryRequested;
    private bool ActivateControl(DependencyObject root,int index)
    {
        var controls=FindInteractiveControls(root).Where(value=>value.IsVisible&&value.IsEnabled).ToArray();if(controls.Length==0)return false;
        switch(controls[Math.Clamp(index,0,controls.Length-1)])
        {
            case Button button:return ActivateButton(button);
            case CheckBox toggle:toggle.IsChecked=toggle.IsChecked!=true;toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));return true;
            case Expander expander:expander.IsExpanded=!expander.IsExpanded;return true;
            case TextBox or PasswordBox:if(DataContext is ConsoleShellViewModel { IsControllerInput:true })TextEntryRequested?.Invoke(controls[Math.Clamp(index,0,controls.Length-1)]);return true;
            case Slider slider:slider.Value=Math.Clamp(slider.Value+5,slider.Minimum,slider.Maximum);return true;
            case ComboBox combo:combo.IsDropDownOpen=!combo.IsDropDownOpen;return true;
            default:return false;
        }
    }
    private static bool ActivateButton(Button button)
    {
        if(button.Command is{} command)
        {
            var parameter=button.CommandParameter;if(!command.CanExecute(parameter))return false;command.Execute(parameter);return true;
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return true;
    }
    private bool ActivateSettingControl(int index,ConsoleShellViewModel viewModel)
    {
        if(index<0||index>=SettingsOptionsList.Items.Count)return false;
        SettingsOptionsList.ScrollIntoView(SettingsOptionsList.Items[index]);SettingsOptionsList.UpdateLayout();
        if(SettingsOptionsList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem container)return false;
        if(FindVisualChildren<CheckBox>(container).FirstOrDefault(value=>value.IsVisible) is not null){viewModel.ActivateSetting(index);Dispatcher.BeginInvoke(()=>FocusListItem(SettingsOptionsList,Math.Min(index,SettingsOptionsList.Items.Count-1)),System.Windows.Threading.DispatcherPriority.Input);return true;}
        if(FindVisualChildren<ComboBox>(container).FirstOrDefault(value=>value.IsVisible) is{} combo){editingSettingIndex=index;editingChoiceOriginal=viewModel.CurrentSettings[index].ChoiceValue;settingChoice=combo;ConsoleChoiceInteraction.Attach(combo).Open();return true;}
        if(FindVisualChildren<Slider>(container).FirstOrDefault(value=>value.IsVisible) is{} slider){editingSettingIndex=index;slider.Focus();return true;}
        if(FindVisualChildren<Button>(container).FirstOrDefault(value=>value.IsVisible&&value.IsEnabled) is{} button)
        {
            if(!ActivateButton(button))return false;
            var target=Math.Min(index,SettingsOptionsList.Items.Count-1);
            Dispatcher.BeginInvoke(()=>FocusListItem(SettingsOptionsList,target),System.Windows.Threading.DispatcherPriority.Input);return true;
        }
        return false;
    }
    private void CloseSettingEditor()
    {
        if(editingSettingIndex<0)return;
        foreach(var combo in FindVisualChildren<ComboBox>(SettingsOptionsList))ConsoleChoiceInteraction.Attach(combo).Cancel();
        settingChoice=null;
        editingSettingIndex=-1;editingChoiceOriginal=null;
    }
    private static IEnumerable<Control> FindInteractiveControls(DependencyObject root)
    {
        foreach(var child in FindVisualChildren<Control>(root))if(child is Button or CheckBox or Slider or ComboBox or Expander or TextBox or PasswordBox)yield return child;
    }
    private static void FocusListItem(ListBox list,int index)
    {
        if(list.Items.Count==0){list.Focus();return;}list.SelectedIndex=Math.Clamp(index,0,list.Items.Count-1);list.ScrollIntoView(list.SelectedItem);list.UpdateLayout();
        if(list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is not ListBoxItem container)return;container.Focus();container.UpdateLayout();
        var scroller=FindVisualChildren<ScrollViewer>(list).FirstOrDefault();if(scroller is null)return;var top=container.TranslatePoint(new Point(0,0),scroller).Y;var bottom=top+container.ActualHeight;var margin=12d;
        if(top<margin)scroller.ScrollToVerticalOffset(Math.Max(0,scroller.VerticalOffset+top-margin));else if(bottom>scroller.ViewportHeight-margin)scroller.ScrollToVerticalOffset(scroller.VerticalOffset+bottom-scroller.ViewportHeight+margin);
    }
    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;foreach(var nested in FindVisualChildren<T>(child))yield return nested;}
    }

    private void GameCarousel_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(DataContext is ConsoleShellViewModel viewModel&&GameCarousel.SelectedItem is ConsoleCarouselItem item)viewModel.SelectedItem=item;
        Dispatcher.BeginInvoke(UpdateFocusedCoverScale);
    }

    private void UpdateFocusedCoverScale()
    {
        if(DataContext is not ConsoleShellViewModel viewModel)return;
        foreach(var item in GameCarousel.Items.OfType<ConsoleCarouselItem>())
        {
            if(GameCarousel.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container)continue;
            var target=viewModel.IsSideCarousel?(ReferenceEquals(item,viewModel.SelectedItem)?viewModel.EffectiveFocusedCoverScale:.55):item.IsFocusedSelection?viewModel.FocusedCoverScale:1d;
            if(container.RenderTransform is not TransformGroup group||group.IsFrozen){group=new TransformGroup();group.Children.Add(new ScaleTransform(1,1));group.Children.Add(new TranslateTransform());container.RenderTransform=group;}var scale=(ScaleTransform)group.Children[0];
            if(Math.Abs(scale.ScaleX-target)<.001&&Math.Abs(scale.ScaleY-target)<.001)continue;
            var from=scale.ScaleX;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
            scale.ScaleX=target;scale.ScaleY=target;
            if(viewModel.ReducedAnimations)continue;
            var animation=new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(140)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,animation,HandoffBehavior.SnapshotAndReplace);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,animation,HandoffBehavior.SnapshotAndReplace);
        }
    }

    public void CapturePng(string path,int width,int height)
    {
        var capture=new ConsoleShellView{DataContext=DataContext,Width=width,Height=height,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch};
        capture.Measure(new Size(width,height));capture.Arrange(new Rect(0,0,width,height));capture.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(capture);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));Directory.CreateDirectory(Path.GetDirectoryName(path)!);using var output=new FileStream(path,FileMode.Create,FileAccess.Write);encoder.Save(output);
    }
}
