using System.Windows;
using System.Windows.Input;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;

public partial class GameEditorWindow
{
    /// <summary>Asks the player which of the results is their game; returns null when none is chosen.</summary>
    internal Func<string,IReadOnlyList<GameCandidate>,GameCandidate?>? CandidateChooser{get;set;}

    private async void MultimediaSearch_Click(object sender,RoutedEventArgs e)=>await SearchByTextAsync();

    private async void MultimediaSearchBox_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;
        e.Handled=true;await SearchByTextAsync();
    }

    // The typed text is only used to search: the card keeps its own name. The chosen store identity is remembered
    // with the card (when saved), so later updates find the game without asking again.
    internal async Task SearchByTextAsync()
    {
        if(multimediaRefresh is null)return;
        var query=MultimediaSearchBox.Text.Trim();
        if(query.Length==0){MultimediaRefreshStatus.Text="Escribe el nombre que quieres buscar.";return;}
        MultimediaSearchButton.IsEnabled=false;MultimediaRefreshStatus.Text=$"Buscando «{query}»…";
        try
        {
            var results=await multimediaRefresh.SearchSimilarAsync(query);
            if(results.Count==0){MultimediaRefreshStatus.Text=$"Sin resultados para «{query}». Prueba con otro nombre.";return;}
            if(Choose(results) is not {} chosen){MultimediaRefreshStatus.Text="No se ha cambiado nada.";return;}
            ApplyIdentity(chosen);
            await UpdateMultimediaAsync();
        }
        catch(Exception ex){MultimediaRefreshStatus.Text="No se pudo buscar: "+ex.Message;}
        finally{MultimediaSearchButton.IsEnabled=true;}
    }

    // Used by "Actualizar multimedia" when the card has no store identity yet. A title that only resembles the name
    // is never applied on its own. Returns false when the player declined every result.
    internal async Task<bool> EnsureStoreIdentityAsync(CancellationToken ct)
    {
        if(multimediaRefresh is null||!string.IsNullOrWhiteSpace(model.Game.MetadataExternalId))return true;
        IReadOnlyList<GameCandidate> results;
        try{results=await multimediaRefresh.SearchSimilarAsync(model.Game.Name,ct);}
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            // The other artwork providers can still answer; the refresh reports its own outcome.
            System.Diagnostics.Debug.WriteLine($"Similar title search unavailable: {ex.Message}");return true;
        }
        if(results.Count==0)return true;
        if(SimilarTitleSearch.FindSameTitle(results,model.Game.Name) is {} same){ApplyIdentity(same);return true;}
        if(Choose(results) is not {} chosen)return false;
        ApplyIdentity(chosen);return true;
    }

    private void ApplyIdentity(GameCandidate candidate)
    {
        model.Game.MetadataProviderId=candidate.ProviderId;model.Game.MetadataExternalId=candidate.ExternalId;
    }

    private GameCandidate? Choose(IReadOnlyList<GameCandidate> results)
    {
        if(CandidateChooser is not null)return CandidateChooser("¿Es alguno de estos?",results);
        var options=results.Select(value=>new ThemedDialogWindow.VersionOption(value.ExternalId!,value.SuggestedName,$"Steam · identificador {value.ExternalId}")).ToArray();
        var id=ThemedDialogWindow.ShowVersionChoice("¿Es alguno de estos?","Elige tu juego. El nombre de la ficha no cambia.",options,DialogOwner);
        return results.FirstOrDefault(value=>value.ExternalId==id);
    }
}
