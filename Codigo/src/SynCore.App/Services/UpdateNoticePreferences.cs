using SynCore.Core;

namespace SynCore.App.Services;

internal sealed class UpdateNoticePreferences(ISettingsRepository settings)
{
    internal const string ShownKey="updates.notice.shown";
    internal const string LaterKey="updates.notice.later";
    private static string Normalize(string version)=>version.Trim().TrimStart('v','V');
    internal async Task<bool> ShouldNotifyAsync(string version)
    {
        var value=Normalize(version);
        return value!=Normalize(await settings.GetAsync(ShownKey)??"")&&value!=Normalize(await settings.GetAsync(LaterKey)??"");
    }
    internal Task RecordAsync(string version,bool later=false)=>settings.SetAsync(later?LaterKey:ShownKey,Normalize(version));
    internal static bool UseBackgroundPanel(bool desktopActive,bool consoleActive,bool gameActive)=>gameActive||!desktopActive&&!consoleActive;
}
