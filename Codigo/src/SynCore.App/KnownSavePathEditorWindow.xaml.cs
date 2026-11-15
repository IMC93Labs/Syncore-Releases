using System.Collections.ObjectModel;
using System.Windows;

namespace SynCore.App;

public sealed class EditableKnownSavePath(string path){public string Path{get;set;}=path;}
public partial class KnownSavePathEditorWindow:Window
{
    private readonly ObservableCollection<EditableKnownSavePath> items=[];
    public IReadOnlyList<string> Paths{get;private set;}=[];
    public KnownSavePathEditorWindow(string gameName,IReadOnlyList<KnownSavePathLibraryPath> paths){InitializeComponent();SynCore.App.Services.PcDialogPresentation.Attach(this);TitleText.Text=$"Rutas conocidas · {gameName}";foreach(var path in paths)items.Add(new(path.PortablePath));PathsList.ItemsSource=items;}
    private void Add_Click(object sender,RoutedEventArgs e){items.Add(new("%APPDATA%\\"));PathsList.SelectedIndex=items.Count-1;}
    private void Delete_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{Tag:EditableKnownSavePath path})items.Remove(path);}
    private void Cancel_Click(object sender,RoutedEventArgs e){DialogResult=false;}
    private void Save_Click(object sender,RoutedEventArgs e){var values=items.Select(value=>value.Path.Trim()).Where(value=>!string.IsNullOrWhiteSpace(value)).ToArray();if(values.Length!=items.Count){ThemedDialogWindow.Show("Ruta incompleta","Completa cada ruta o elimínala antes de guardar.",owner:this);return;}Paths=values;DialogResult=true;}
}
