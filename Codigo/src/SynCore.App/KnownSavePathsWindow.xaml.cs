using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace SynCore.App;

public sealed record KnownSavePathLibraryPath(string PortablePath,string ResolvedPath);
public sealed class KnownSavePathLibraryGame(Guid gameId,string gameName,string displayIconPath,string aliases,IReadOnlyList<KnownSavePathLibraryPath> paths)
{
    public Guid GameId{get;}=gameId;public string GameName{get;}=gameName;public string DisplayIconPath{get;}=displayIconPath;public string Aliases{get;}=aliases;public ObservableCollection<KnownSavePathLibraryPath> Paths{get;}=new(paths);
}

public partial class KnownSavePathsWindow:Window
{
    private const string FallbackIcon="/SynCore;component/Assets/Branding/avatar-tile-logo.png";private readonly IReadOnlyList<KnownSavePathLibraryGame> all;private readonly Func<Guid,IReadOnlyList<string>,Task> save;
    public KnownSavePathsWindow(IEnumerable<KnownSavePathKnowledgeItem> values,Func<Guid,IReadOnlyList<string>,Task> save,IWindowThemeService theme)
    {
        InitializeComponent();SynCore.App.Services.PcDialogPresentation.Attach(this);this.save=save;all=BuildLibrary(values);CountText.Text=$"{all.Count} juego(s) · {all.Sum(value=>value.Paths.Count)} ruta(s) · puede incluir juegos quitados de la biblioteca";SearchBox.Text="";ApplyFilter();Loaded+=(_,_)=>SearchBox.Focus();
    }
    internal static IReadOnlyList<KnownSavePathLibraryGame> BuildLibrary(IEnumerable<KnownSavePathKnowledgeItem> values)=>values.GroupBy(value=>GameNameNormalizer.Normalize(value.GameName),StringComparer.OrdinalIgnoreCase).Select(group=>{var preferred=group.OrderByDescending(value=>value.IsActive).ThenByDescending(value=>value.ModifiedUtc).First();var paths=group.Select(value=>(Value:value,Path:PortableSavePath.CanonicalPortable(value.PortablePath))).Where(value=>value.Path is not null).GroupBy(value=>value.Path!,StringComparer.OrdinalIgnoreCase).Select(value=>value.First()).OrderBy(value=>value.Path,StringComparer.OrdinalIgnoreCase).Select(value=>new KnownSavePathLibraryPath(value.Path!,PortableSavePath.Expand(value.Path!))).ToArray();var icon=group.OrderByDescending(value=>value.IsActive).ThenByDescending(value=>value.ModifiedUtc).Select(value=>value.IconPath).FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value)&&File.Exists(value))??FallbackIcon;return new KnownSavePathLibraryGame(preferred.GameId,preferred.GameName,icon,string.Join(" ",group.Select(value=>value.Aliases).Distinct(StringComparer.OrdinalIgnoreCase)),paths);}).OrderBy(value=>value.GameName,StringComparer.CurrentCultureIgnoreCase).ToArray();
    internal static bool Matches(KnownSavePathLibraryGame value,string? query){if(string.IsNullOrWhiteSpace(query))return true;var text=query.Trim();return value.GameName.Contains(text,StringComparison.CurrentCultureIgnoreCase)||value.Aliases.Contains(text,StringComparison.CurrentCultureIgnoreCase)||value.Paths.Any(path=>path.PortablePath.Contains(text,StringComparison.OrdinalIgnoreCase)||path.ResolvedPath.Contains(text,StringComparison.CurrentCultureIgnoreCase));}
    private void ApplyFilter(){var filtered=all.Where(value=>Matches(value,SearchBox.Text)).ToArray();GameList.ItemsSource=filtered;CountText.Text=$"{filtered.Length} de {all.Count} juego(s) · {filtered.Sum(value=>value.Paths.Count)} ruta(s) · puede incluir juegos quitados de la biblioteca";}
    private void SearchBox_TextChanged(object sender,System.Windows.Controls.TextChangedEventArgs e){if(IsInitialized)ApplyFilter();}
    private async void EditPaths_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{Tag:KnownSavePathLibraryGame game})return;var editor=new KnownSavePathEditorWindow(game.GameName,game.Paths);editor.Owner=this;if(editor.ShowDialog()!=true)return;try{await save(game.GameId,editor.Paths);UpdatePathsInPlace(game.Paths,editor.Paths);if(string.IsNullOrWhiteSpace(SearchBox.Text))UpdateCountText(all);else ApplyFilter();}catch(Exception ex){ThemedDialogWindow.Show("No se pudieron actualizar las rutas",ex.Message,owner:this);}}
    internal static void UpdatePathsInPlace(ObservableCollection<KnownSavePathLibraryPath> current,IEnumerable<string> values)
    {
        var desired=values.Select(PortableSavePath.CanonicalPortable).Where(value=>value is not null).Select(value=>new KnownSavePathLibraryPath(value!,PortableSavePath.Expand(value!))).DistinctBy(value=>value.PortablePath,StringComparer.OrdinalIgnoreCase).OrderBy(value=>value.PortablePath,StringComparer.OrdinalIgnoreCase).ToArray();for(var index=0;index<desired.Length;index++){var match=-1;for(var candidate=index;candidate<current.Count;candidate++)if(current[candidate].PortablePath.Equals(desired[index].PortablePath,StringComparison.OrdinalIgnoreCase)){match=candidate;break;}if(match<0)current.Insert(index,desired[index]);else if(match!=index)current.Move(match,index);}while(current.Count>desired.Length)current.RemoveAt(current.Count-1);
    }
    private void UpdateCountText(IEnumerable<KnownSavePathLibraryGame> values){var visible=values.ToArray();CountText.Text=$"{visible.Length} de {all.Count} juego(s) · {visible.Sum(value=>value.Paths.Count)} ruta(s) · puede incluir juegos quitados de la biblioteca";}
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
    private void Window_KeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Escape){Close();e.Handled=true;}}
    private void Header_MouseLeftButtonDown(object sender,MouseButtonEventArgs e){if(e.ChangedButton!=MouseButton.Left||e.ButtonState!=MouseButtonState.Pressed)return;DragMove();e.Handled=true;}
}
