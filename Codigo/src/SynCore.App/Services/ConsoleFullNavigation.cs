namespace SynCore.App.Services;

public enum ConsoleNavigationSurface
{
    None,
    DetailsActions,
    CopiesFilters,
    CopiesCheck,
    CopiesList,
    CopiesDetails,
    CopiesTechnical,
    CopiesBack,
    SearchKeyboard,
    SearchResults,
    SettingsTabs,
    SettingsOptions,
    SettingsActions,
    CloudActions,
    QuickMenu,
    ActivityList
}

public sealed class ConsoleFullNavigation
{
    private int copiesListIndex;
    public ConsoleNavigationSurface Surface { get; private set; }
    public int Index { get; private set; }

    public void Reset(ConsoleView view,int selectedTab=0)
    {
        (Surface,Index)=view switch
        {
            ConsoleView.Details=>(ConsoleNavigationSurface.DetailsActions,0),
            ConsoleView.Copies=>(ConsoleNavigationSurface.CopiesFilters,0),
            ConsoleView.Search=>(ConsoleNavigationSurface.SearchKeyboard,0),
            ConsoleView.Settings=>(ConsoleNavigationSurface.SettingsTabs,Math.Max(0,selectedTab)),
            ConsoleView.QuickMenu=>(ConsoleNavigationSurface.QuickMenu,0),
            ConsoleView.Activity=>(ConsoleNavigationSurface.ActivityList,0),
            _=>(ConsoleNavigationSurface.None,0)
        };
    }

    public void OpenCloud(){Surface=ConsoleNavigationSurface.CloudActions;Index=0;}
    public void Restore(ConsoleNavigationSurface surface,int index)
    {
        Surface=surface;Index=Math.Max(0,index);
    }

    public bool Move(ConsoleAction action,int itemCount,int secondaryCount=0,int columns=7,int tertiaryCount=0,bool technicalVisible=false)
    {
        var before=(Surface,Index);itemCount=Math.Max(0,itemCount);
        switch(Surface)
        {
            case ConsoleNavigationSurface.DetailsActions:
                if(action is ConsoleAction.Left or ConsoleAction.Up)Index=(Index+Math.Max(1,itemCount)-1)%Math.Max(1,itemCount);
                else if(action is ConsoleAction.Right or ConsoleAction.Down)Index=(Index+1)%Math.Max(1,itemCount);
                break;
            case ConsoleNavigationSurface.QuickMenu:
                Index=Circular(Index,itemCount,action);
                break;
            case ConsoleNavigationSurface.CloudActions:
            case ConsoleNavigationSurface.ActivityList:
                Index=Vertical(Index,itemCount,action);
                break;
            case ConsoleNavigationSurface.CopiesFilters:
                if(action==ConsoleAction.Left)Index=Math.Max(0,Index-1);
                else if(action==ConsoleAction.Right)Index=Math.Min(Math.Max(0,itemCount-1),Index+1);
                else if(action==ConsoleAction.Up){Surface=ConsoleNavigationSurface.CopiesCheck;Index=0;}
                else if(action==ConsoleAction.Down){Surface=secondaryCount>0?ConsoleNavigationSurface.CopiesList:ConsoleNavigationSurface.CopiesBack;Index=0;}
                break;
            case ConsoleNavigationSurface.CopiesCheck:
                if(action==ConsoleAction.Left)Index=0;else if(action==ConsoleAction.Right)Index=1;
                else if(action==ConsoleAction.Down){Surface=ConsoleNavigationSurface.CopiesFilters;Index=0;}
                break;
            case ConsoleNavigationSurface.CopiesList:
                if(action==ConsoleAction.Up&&Index==0){Surface=ConsoleNavigationSurface.CopiesFilters;Index=0;}
                else if(action==ConsoleAction.Right&&secondaryCount>0){copiesListIndex=Index;Surface=ConsoleNavigationSurface.CopiesDetails;Index=0;}
                else if(action==ConsoleAction.Down&&Index>=secondaryCount-1){Surface=ConsoleNavigationSurface.CopiesBack;Index=0;}
                else {Index=Vertical(Index,secondaryCount,action);copiesListIndex=Index;}
                break;
            case ConsoleNavigationSurface.CopiesDetails:
                if(action==ConsoleAction.Left){Surface=ConsoleNavigationSurface.CopiesList;Index=Math.Clamp(copiesListIndex,0,Math.Max(0,secondaryCount-1));}
                else if(action==ConsoleAction.Down&&technicalVisible&&Index>=tertiaryCount-1){Surface=ConsoleNavigationSurface.CopiesTechnical;Index=0;}
                else if(action==ConsoleAction.Down&&Index>=tertiaryCount-1){Surface=ConsoleNavigationSurface.CopiesBack;Index=0;}
                else Index=Vertical(Index,tertiaryCount,action);
                break;
            case ConsoleNavigationSurface.CopiesTechnical:
                if(action is ConsoleAction.Left or ConsoleAction.Up){Surface=ConsoleNavigationSurface.CopiesDetails;Index=Math.Max(0,tertiaryCount-1);}
                break;
            case ConsoleNavigationSurface.CopiesBack:
                if(action==ConsoleAction.Up){Surface=secondaryCount>0?ConsoleNavigationSurface.CopiesList:ConsoleNavigationSurface.CopiesFilters;Index=secondaryCount>0?secondaryCount-1:0;}
                break;
            case ConsoleNavigationSurface.SettingsTabs:
                if(action==ConsoleAction.Right&&secondaryCount>0){Surface=ConsoleNavigationSurface.SettingsOptions;Index=0;}
                else Index=Circular(Index,itemCount,action);
                break;
            case ConsoleNavigationSurface.SettingsOptions:
                if(action==ConsoleAction.Left){Surface=ConsoleNavigationSurface.SettingsTabs;Index=0;}
                else if(action==ConsoleAction.Right&&tertiaryCount>0){Surface=ConsoleNavigationSurface.SettingsActions;Index=0;}
                else Index=Circular(Index,secondaryCount,action);
                break;
            case ConsoleNavigationSurface.SettingsActions:
                if(action==ConsoleAction.Left&&secondaryCount>0){Surface=ConsoleNavigationSurface.SettingsOptions;Index=Math.Max(0,secondaryCount-1);}
                else Index=Circular(Index,tertiaryCount,action);
                break;
            case ConsoleNavigationSurface.SearchKeyboard:
                if(action==ConsoleAction.Left)Index=Math.Max(0,Index-1);
                else if(action==ConsoleAction.Right&&Index<itemCount-1)Index++;
                else if(action==ConsoleAction.Right&&secondaryCount>0){Surface=ConsoleNavigationSurface.SearchResults;Index=0;}
                else if(action==ConsoleAction.Up)Index=Math.Max(0,Index-columns);
                else if(action==ConsoleAction.Down)Index=Math.Min(Math.Max(0,itemCount-1),Index+columns);
                break;
            case ConsoleNavigationSurface.SearchResults:
                if(action==ConsoleAction.Left){Surface=ConsoleNavigationSurface.SearchKeyboard;Index=0;}
                else Index=Vertical(Index,secondaryCount,action);
                break;
        }
        return before!=(Surface,Index);
    }

    public void SetIndex(int value,int count)=>Index=Math.Clamp(value,0,Math.Max(0,count-1));

    private static int Circular(int index,int count,ConsoleAction action)=>count<=0?0:action==ConsoleAction.Up?(index+count-1)%count:action==ConsoleAction.Down?(index+1)%count:Math.Clamp(index,0,count-1);

    private static int Vertical(int index,int count,ConsoleAction action)
    {
        if(count<=0)return 0;
        return action switch{ConsoleAction.Up=>Math.Max(0,index-1),ConsoleAction.Down=>Math.Min(count-1,index+1),_=>Math.Clamp(index,0,count-1)};
    }
}
