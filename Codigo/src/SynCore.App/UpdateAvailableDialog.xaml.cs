using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SynCore.App;

public partial class UpdateAvailableDialog : UserControl
{
    internal enum NoteKind{Heading,Bullet,Paragraph}
    internal sealed record NoteLine(NoteKind Kind,string Text);
    internal event EventHandler? UpdateRequested;
    internal event EventHandler? Postponed;

    public UpdateAvailableDialog()=>InitializeComponent();

    internal void Present(string version,string? notes)
    {
        VersionText.Text="v"+version.TrimStart('v','V');NotesViewer.Document=BuildDocument(notes);Visibility=Visibility.Visible;Panel.SetZIndex(this,1000);Dispatcher.BeginInvoke(()=>LaterButton.Focus(),DispatcherPriority.Input);
    }

    private FlowDocument BuildDocument(string? notes)
    {
        var document=new FlowDocument{PagePadding=new Thickness(0),ColumnWidth=double.PositiveInfinity,Background=Brushes.Transparent,FontFamily=FontFamily,FontSize=14};
        var primary=TryFindResource("TextPrimaryBrush") as Brush??Brushes.White;var secondary=TryFindResource("TextSecondaryBrush") as Brush??Brushes.LightGray;
        foreach(var line in ParseNotes(notes))
        {
            var paragraph=new Paragraph{Margin=new Thickness(0,line.Kind==NoteKind.Heading?8:2,0,line.Kind==NoteKind.Heading?5:4),Foreground=line.Kind==NoteKind.Heading?primary:secondary,FontWeight=line.Kind==NoteKind.Heading?FontWeights.SemiBold:FontWeights.Normal};
            if(line.Kind==NoteKind.Bullet)paragraph.Inlines.Add(new Run("•  "){Foreground=TryFindResource("BrandCyanBrush") as Brush??primary});paragraph.Inlines.Add(new Run(line.Text));document.Blocks.Add(paragraph);
        }
        if(document.Blocks.Count==0)document.Blocks.Add(new Paragraph(new Run("Consulta GitHub Releases para ver las novedades.")){Foreground=secondary,Margin=new Thickness(0)});return document;
    }

    internal static IReadOnlyList<NoteLine> ParseNotes(string? notes)
    {
        if(string.IsNullOrWhiteSpace(notes))return [];
        var result=new List<NoteLine>();foreach(var raw in notes.Replace("\r",string.Empty,StringComparison.Ordinal).Split('\n'))
        {
            var line=raw.Trim();if(line.Length==0||line.All(character=>character is '-' or '_' or '*'))continue;
            if(line.StartsWith('#')){var text=line.TrimStart('#').Trim();if(text.Length>0)result.Add(new(NoteKind.Heading,text));continue;}
            if(line.StartsWith("- ")||line.StartsWith("* ")||line.StartsWith("• ")){result.Add(new(NoteKind.Bullet,line[2..].Trim()));continue;}
            result.Add(new(NoteKind.Paragraph,line));
        }
        return result;
    }

    private void Postpone_Click(object sender,RoutedEventArgs e){Visibility=Visibility.Collapsed;Postponed?.Invoke(this,EventArgs.Empty);}
    private void Update_Click(object sender,RoutedEventArgs e){Visibility=Visibility.Collapsed;UpdateRequested?.Invoke(this,EventArgs.Empty);}
    private void Dialog_PreviewKeyDown(object sender,KeyEventArgs e){if(e.Key!=Key.Escape)return;e.Handled=true;Visibility=Visibility.Collapsed;Postponed?.Invoke(this,EventArgs.Empty);}
}
