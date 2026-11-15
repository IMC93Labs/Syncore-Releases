using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using SynCore.Core;
using SynCore.App.Services;

namespace SynCore.App;
internal sealed partial class ConsoleAddGameView
{
    private readonly TextBlock candidateHeading=new(){Foreground=Brushes.LightGray,FontSize=18,Margin=new(5,8,5,5)};
    private GameCandidate[] allCandidates=[];
    private bool rebindingCandidates;
    private int lastMediaColumn;
    private void InitializeCandidateRow()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(candidates,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(candidates,ScrollBarVisibility.Disabled);
        candidates.ItemsPanel=(ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><UniformGrid Rows=\"1\" Columns=\"3\"/></ItemsPanelTemplate>");
        candidates.DisplayMemberPath="";
        candidates.ItemTemplate=(DataTemplate)XamlReader.Parse("<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><TextBlock Text=\"{Binding SuggestedName}\" ToolTip=\"{Binding SuggestedName}\" TextTrimming=\"CharacterEllipsis\" VerticalAlignment=\"Center\" Margin=\"10\"/></DataTemplate>");
        candidates.SelectionChanged+=(_,_)=>{if(!rebindingCandidates&&choosingMetadata&&candidates.SelectedItem is GameCandidate)BeginCandidatePreview();};
        candidates.GotKeyboardFocus+=(_,_)=>{if(!rebindingCandidates)candidateNavigation=true;};
    }
    private void SetCandidates(GameCandidate[] values,GameCandidate? selected)
    {
        allCandidates=values;
        var index=selected is null?-1:Array.FindIndex(values,x=>x.ProviderId==selected.ProviderId&&x.ExternalId==selected.ExternalId&&x.SuggestedName==selected.SuggestedName);
        ShowCandidateIndex(Math.Max(0,index));
    }
    private void ShowCandidateIndex(int index)
    {
        var restoreImages=!candidateNavigation;var previousFocus=focus;rebindingCandidates=true;
        try
        {
            var page=index/3;candidates.ItemsSource=allCandidates.Skip(page*3).Take(3).ToArray();
            candidates.SelectedItem=index<allCandidates.Length?allCandidates[index]:null;
            candidateHeading.Text=$"COINCIDENCIAS · {allCandidates.Length} · Página {page+1}/{Math.Max(1,(allCandidates.Length+2)/3)}";
        }
        finally{rebindingCandidates=false;if(restoreImages&&actions.Count>previousFocus){focus=previousFocus;FocusAction();}}
    }
    private void MoveCandidate(int delta)
    {
        if(allCandidates.Length==0)return;var current=Array.IndexOf(allCandidates,candidates.SelectedItem as GameCandidate);
        ShowCandidateIndex((Math.Max(0,current)+delta%allCandidates.Length+allCandidates.Length)%allCandidates.Length);BeginCandidatePreview();
    }
    private void NavigateWizard(ConsoleAction action)
    {
        if(actions.Count==0)return;
        var media=wizardPage<=1&&!final&&actions.Count>=4&&mediaImages.Count==4?4:0;
        if(media>0&&focus<media)
        {
            if(action is ConsoleAction.Left or ConsoleAction.Right){focus=(focus+(action==ConsoleAction.Left?3:1))%4;lastMediaColumn=focus;}
            else if(action==ConsoleAction.Down)
            {
                lastMediaColumn=focus;
                if(choosingMetadata){if(allCandidates.Length>0){var index=Math.Max(0,Array.IndexOf(allCandidates,candidates.SelectedItem as GameCandidate));ShowCandidateIndex(index/3*3);BeginCandidatePreview();}candidateNavigation=true;candidates.Focus();return;}
                focus=media;
            }
            else focus=actions.Count-1;
        }
        else
        {
            var columns=actionRows.Columns;var index=Math.Max(0,focus-media);var row=index/columns;var column=index%columns;
            if(action is ConsoleAction.Left or ConsoleAction.Right)
            {
                var start=media+row*columns;var count=Math.Min(columns,actions.Count-start);focus=start+(column+(action==ConsoleAction.Left?count-1:1))%count;
            }
            else if(action==ConsoleAction.Up)
            {
                if(row>0)focus-=columns;
                else if(media>0)
                {
                    if(choosingMetadata){candidateNavigation=true;candidates.Focus();return;}
                    focus=lastMediaColumn;
                }
                else focus=Math.Min(actions.Count-1,((actions.Count-1)/columns)*columns+column);
            }
            else if(focus+columns<actions.Count)focus+=columns;
            else if(media>0)focus=lastMediaColumn;
            else focus=column<actions.Count?column:0;
        }
        FocusAction();
    }
}
