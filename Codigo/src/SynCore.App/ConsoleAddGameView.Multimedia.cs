using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
namespace SynCore.App;
internal sealed partial class ConsoleAddGameView
{
    private static readonly VisualAssetLogicalType[] MediaTypes=[VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo,VisualAssetLogicalType.Icon];
    private readonly Dictionary<VisualAssetLogicalType,Image> mediaImages=[];private readonly Dictionary<VisualAssetLogicalType,TextBlock> mediaLabels=[];
    private readonly SemaphoreSlim previewGate=new(1,1);
    private CancellationTokenSource? previewCancellation,galleryCancellation;
    private Task previewTask=Task.CompletedTask;private GameCandidate? previewRequested;
    private readonly Grid gallery=new(){Visibility=Visibility.Collapsed,Background=new SolidColorBrush(Color.FromRgb(7,16,23)),Margin=new(24)};
    private readonly TextBlock galleryTitle=new(){FontSize=30,Foreground=Brushes.White,Margin=new(12)};
    private readonly ConsoleCommandBar galleryHints=new();
    private readonly TextBlock galleryStatus=new(){FontSize=18,Foreground=Brushes.LightGray,TextWrapping=TextWrapping.Wrap,Margin=new(12)};
    private readonly ListBox galleryItems=new(){Background=Brushes.Transparent,BorderThickness=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly System.Collections.ObjectModel.ObservableCollection<ConsoleVisualCandidateChoice> galleryChoices=[];
    private readonly ConsolePageIndicator galleryPageIndicator=new(){HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,12,0,12)};private VisualAssetLogicalType galleryType;private bool gallerySaving;private int galleryPage;private CancellationTokenSource? thumbnailCancellation;
    private static string MediaName(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>"Portada",VisualAssetLogicalType.FullscreenBackground=>"Fondo",VisualAssetLogicalType.Logo=>"Logo",_=>"Icono"};
    private string? MediaPath(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>game?.CoverPath,VisualAssetLogicalType.FullscreenBackground=>game?.FullscreenBackgroundPath??game?.BackgroundPath,VisualAssetLogicalType.Logo=>game?.LogoPath,_=>game?.IconPath};
    private void AddMediaCards()
    {
        mediaImages.Clear();mediaLabels.Clear();var strip=new Grid{Margin=new(0,10,0,10)};
        foreach(var width in new[]{1.1,1.8,1.1,.8})strip.ColumnDefinitions.Add(new(){Width=new(width,GridUnitType.Star)});
        buttons.Children.Add(strip);var row=new List<Button>();rows.Add(row);
        foreach(var type in MediaTypes)
        {
            var b=CreateButton(MediaName(type)+" · cambiar imagen",()=>OpenGallery(type));row.Add(b);b.Height=double.NaN;b.Margin=new(5);b.Padding=new(10);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            var image=new Image{Height=MediaCardHeight,Stretch=Stretch.Uniform};mediaImages[type]=image;
            var content=new StackPanel();content.Children.Add(image);var label=new TextBlock{Text=MediaName(type)+" · Cargando…",FontSize=17,HorizontalAlignment=HorizontalAlignment.Center};mediaLabels[type]=label;content.Children.Add(label);
            b.Content=content;Grid.SetColumn(b,Array.IndexOf(MediaTypes,type));strip.Children.Add(b);
            _=LoadMediaCardAsync(type,image,MediaPath(type));
        }
    }
    private double MediaCardHeight=>advancedOptions?200:250;
    private void ResizeMediaCards(){foreach(var image in mediaImages.Values)image.Height=MediaCardHeight;}
    private void RefreshMediaCards()
    {
        foreach(var (type,image) in mediaImages)_=LoadMediaCardAsync(type,image,MediaPath(type));
    }
    private async Task LoadMediaCardAsync(VisualAssetLogicalType type,Image image,string? path)
    {
        var bitmap=await Task.Run(()=>ConsoleBackgroundImageService.TryLoad(path));
        if(closed||!mediaImages.TryGetValue(type,out var current)||!ReferenceEquals(image,current)||MediaPath(type)!=path)return;
        image.Source=bitmap;if(mediaLabels.TryGetValue(type,out var label))label.Text=MediaName(type)+(bitmap is null?" · Elegir":" · Cambiar");
        if(type==VisualAssetLogicalType.Cover||(type==VisualAssetLogicalType.Icon&&game?.CoverPath is null))artwork.Source=bitmap;
    }
    private void BeginCandidatePreview(GameCandidate? value=null)
    {
        value??=candidates.SelectedItem as GameCandidate;if(value is null||game is null||closed)return;
        if(ReferenceEquals(previewRequested,value)&&previewCancellation?.IsCancellationRequested==false)return;
        previewCancellation?.Cancel();previewCancellation?.Dispose();previewCancellation=new();previewRequested=value;
        previewTask=PrepareCandidatePreviewAsync(value,previewCancellation.Token);
    }
    private async Task PrepareCandidatePreviewAsync(GameCandidate value,CancellationToken token)
    {
        var entered=false;
        try
        {
            await previewGate.WaitAsync(token);entered=true;token.ThrowIfCancellationRequested();
            if(game is null)return;var draft=GameEditorWorkflow.Clone(game);
            draft.Name=value.SuggestedName;draft.SortName=draft.Name;draft.MetadataProviderId=value.ProviderId;draft.MetadataExternalId=value.ExternalId;
            var details=await assistant.GetDetailsAsync(value,token);token.ThrowIfCancellationRequested();
            if(details is not null)GameMetadataMerger.ApplyWithoutVisualAssets(draft,details);
            AddGameDraftMultimediaSession? session=null;
            if(assets is not null&&selector is not null&&multimedia is not null)
            {
                session=new(draft,multimedia,selector,assets,paths);await session.RefreshAsync(details,analysis?.IconPath,token);
            }
            token.ThrowIfCancellationRequested();if(closed||!ReferenceEquals(previewRequested,value))return;
            game=draft;draftMedia=session;chosen=value;RefreshMediaCards();
            if(wizardPage==0)message.Text=searchingMetadata?"Identificación e imágenes propuestas · buscando más coincidencias…":"Identificación e imágenes propuestas · Revisa las imágenes y elige la coincidencia antes de continuar.";
        }
        catch(OperationCanceledException){}
        catch(Exception e)when(e is not OutOfMemoryException){if(!closed&&!token.IsCancellationRequested)message.Text="No se pudo completar la propuesta: "+e.Message+". Puedes usar la identificación local.";}
        finally{if(entered)previewGate.Release();}
    }
    private void InitializeMediaGallery()
    {
        gallery.RowDefinitions.Add(new(){Height=GridLength.Auto});gallery.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});gallery.RowDefinitions.Add(new(){Height=GridLength.Auto});
        gallery.Children.Add(galleryTitle);Grid.SetRow(galleryItems,1);galleryItems.Margin=new(0,0,20,0);gallery.Children.Add(galleryItems);Grid.SetRow(galleryPageIndicator,1);gallery.Children.Add(galleryPageIndicator);var footer=new StackPanel();footer.Children.Add(galleryStatus);footer.Children.Add(galleryHints);Grid.SetRow(footer,2);gallery.Children.Add(footer);galleryHints.SetContextHints((ConsoleAction.Accept,"Elegir"),(ConsoleAction.Back,"Volver"),(ConsoleAction.None,"Mover"),(ConsoleAction.PreviousPage,"Tipo"),(ConsoleAction.Home,"Página"),(ConsoleAction.Details,"Automático"));
        ScrollViewer.SetVerticalScrollBarVisibility(galleryItems,ScrollBarVisibility.Disabled);ScrollViewer.SetHorizontalScrollBarVisibility(galleryItems,ScrollBarVisibility.Disabled);
        galleryItems.ItemsPanel=(ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><UniformGrid Columns=\"4\" Rows=\"2\"/></ItemsPanelTemplate>");
        galleryItems.ItemTemplate=(DataTemplate)XamlReader.Parse("""
<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><StackPanel Margin="12"><Image Source="{Binding ThumbnailImage}" Height="220" Stretch="Uniform"/><TextBlock Text="{Binding Label}" Foreground="#F4F8F5" FontSize="20" TextWrapping="Wrap" MaxHeight="54" TextTrimming="CharacterEllipsis" ToolTip="{Binding Label}"/><TextBlock Text="{Binding IsCurrent,StringFormat=En uso: {0}}" Foreground="#B2E36D" FontSize="14"/></StackPanel></DataTemplate>
""");
        var style=new Style(typeof(ListBoxItem));style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(3)));style.Setters.Add(new Setter(Control.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(35,58,65))));style.Setters.Add(new Setter(Control.BackgroundProperty,new SolidColorBrush(Color.FromRgb(16,29,37))));
        var selected=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};selected.Setters.Add(new Setter(Control.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(187,250,24))));selected.Setters.Add(new Setter(Control.BackgroundProperty,new SolidColorBrush(Color.FromRgb(42,65,40))));style.Triggers.Add(selected);style.Setters.Add(new Setter(Control.TemplateProperty,(ControlTemplate)XamlReader.Parse("<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"ListBoxItem\"><Border CornerRadius=\"12\" Background=\"{TemplateBinding Background}\" BorderBrush=\"{TemplateBinding BorderBrush}\" BorderThickness=\"{TemplateBinding BorderThickness}\"><ContentPresenter/></Border></ControlTemplate>")));galleryItems.ItemContainerStyle=style;
        galleryItems.MouseDoubleClick+=(_,_)=>_=ChooseGalleryAsync();gallery.Width=1600;gallery.Height=900;gallery.Margin=new(0);var galleryHost=new Viewbox{Stretch=Stretch.Uniform,Child=gallery};galleryHost.SetBinding(VisibilityProperty,new System.Windows.Data.Binding(nameof(Visibility)){Source=gallery});Children.Add(galleryHost);Panel.SetZIndex(galleryHost,2);
    }
    private void OpenGallery(VisualAssetLogicalType type)
    {
        if(!previewTask.IsCompleted||(wizardPage==0&&previewRequested is not null&&!ReferenceEquals(chosen,previewRequested))){message.Text="Preparando la propuesta seleccionada… La navegación sigue disponible.";return;}
        if(game is null||selector is null||draftMedia is null){message.Text="Preparando imágenes… Puedes continuar cuando termine la propuesta, o añadir el juego sin imágenes.";return;}
        searchingMetadata=false;cancellation.Cancel();
        galleryCancellation?.Cancel();galleryCancellation?.Dispose();galleryCancellation=new();galleryType=type;gallerySaving=false;
        galleryTitle.Text="GALERÍA · "+MediaName(type).ToUpperInvariant();galleryStatus.Text="Selecciona una imagen para aplicarla; volver conserva la anterior.";
        var rankings=ConsoleGameEditorOverlay.CandidatesFor(type,draftMedia.Rankings);var currentPath=MediaPath(type);var applied=selector.GetAppliedSelection(game.Id,type);
        galleryChoices.Clear();foreach(var entry in VisualCandidateDisplayList.Build(type,rankings,currentPath,applied,null))galleryChoices.Add(new(entry,game.Id,type));
        gallery.Visibility=Visibility.Visible;ShowGalleryIndex(0);galleryItems.Focus();
        if(galleryChoices.Count==0)galleryStatus.Text="No hay alternativas para esta imagen. Volver conserva la selección.";

    }
    private async Task LoadGalleryThumbnailsAsync(ConsoleVisualCandidateChoice[] choices,CancellationToken token)
    {
        try{foreach(var choice in choices){token.ThrowIfCancellationRequested();var image=await VisualPreviewImageCache.LoadAsync(choice.CacheRequest,VisualPreviewVariant.Thumbnail,token);if(image is not null)choice.ThumbnailImage=image;}}
        catch(OperationCanceledException){}catch(Exception e)when(e is not OutOfMemoryException){if(!token.IsCancellationRequested)galleryStatus.Text="Algunas vistas previas no están disponibles.";}
    }
    private void ShowGalleryIndex(int index)
    {
        galleryPage=index/8;galleryPageIndicator.Show(galleryPage,(galleryChoices.Count+7)/8);var page=galleryChoices.Skip(galleryPage*8).Take(8).ToArray();galleryItems.ItemsSource=page;
        galleryItems.SelectedItem=index<galleryChoices.Count?galleryChoices[index]:null;
        galleryTitle.Text=$"GALERÍA · {MediaName(galleryType).ToUpperInvariant()} · Página {galleryPage+1}/{Math.Max(1,(galleryChoices.Count+7)/8)}";
        thumbnailCancellation?.Cancel();thumbnailCancellation?.Dispose();thumbnailCancellation=CancellationTokenSource.CreateLinkedTokenSource(galleryCancellation!.Token);
        _=LoadGalleryThumbnailsAsync(page,thumbnailCancellation.Token);
    }
    private void CloseGallery(){thumbnailCancellation?.Cancel();galleryCancellation?.Cancel();gallery.Visibility=Visibility.Collapsed;gallerySaving=false;RefreshMediaCards();FocusAction();}
    private async Task ChooseGalleryAsync(bool automatic=false)
    {
        if(game is null||selector is null||draftMedia is null||gallerySaving)return;var selected=galleryItems.SelectedItem as ConsoleVisualCandidateChoice;if(!automatic&&selected is null)return;
        if(!automatic&&selected!.IsCurrent){CloseGallery();return;}
        var token=galleryCancellation!.Token;gallerySaving=true;galleryStatus.Text="Preparando imagen original… Puedes volver para cancelar.";
        try
        {
            if(automatic)await draftMedia.ApplyAsync([new(galleryType,RestoreAutomatic:true)],token);
            else
            {
                var prepared=await selector.PrepareCandidateAsync(game.Id,galleryType,selected!.Ranked,token);token.ThrowIfCancellationRequested();
                if(prepared is null){galleryStatus.Text="No se pudo obtener el original · elige otra imagen";return;}
                await draftMedia.ApplyAsync([new(galleryType,RemoteSelection:prepared)],token);
            }
            if(!token.IsCancellationRequested)CloseGallery();
        }
        catch(OperationCanceledException){}catch(Exception e)when(e is not OutOfMemoryException){if(!token.IsCancellationRequested)galleryStatus.Text="No se cambió la imagen: "+e.Message;}
        finally{gallerySaving=false;}
    }
    private void HandleGallery(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){CloseGallery();return;}if(gallerySaving)return;
        if(action==ConsoleAction.Accept){_=ChooseGalleryAsync();return;}if(action==ConsoleAction.Details){_=ChooseGalleryAsync(true);return;}
        if(action is ConsoleAction.NextPage or ConsoleAction.PreviousPage){var index=Array.IndexOf(MediaTypes,galleryType);OpenGallery(MediaTypes[(index+(action==ConsoleAction.NextPage?1:3))%4]);return;}
        if(action is ConsoleAction.Home or ConsoleAction.End)
        {
            if(galleryChoices.Count>0){var current=galleryItems.SelectedItem is ConsoleVisualCandidateChoice item?galleryChoices.IndexOf(item):0;ShowGalleryIndex((current+(action==ConsoleAction.Home?-8:8)+galleryChoices.Count*8)%galleryChoices.Count);}return;
        }
        const int columns=4;var delta=action switch{ConsoleAction.Left=>-1,ConsoleAction.Right=>1,ConsoleAction.Up=>-columns,ConsoleAction.Down=>columns,_=>0};
        if(delta!=0&&galleryChoices.Count>0){var current=galleryItems.SelectedItem is ConsoleVisualCandidateChoice selected?galleryChoices.IndexOf(selected):0;ShowGalleryIndex((Math.Max(0,current)+delta+galleryChoices.Count)%galleryChoices.Count);}
    }
}
