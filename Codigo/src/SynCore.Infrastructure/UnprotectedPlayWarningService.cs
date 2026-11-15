using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class UnprotectedPlayWarningService(ISettingsRepository settings)
{
    public static string Key(Guid gameId)=>$"play.unprotected-warning.disabled.{gameId:N}";
    public async Task<bool> ShouldWarnAsync(Guid gameId,CancellationToken ct=default)=>!string.Equals(await settings.GetAsync(Key(gameId),ct),"true",StringComparison.OrdinalIgnoreCase);
    public Task SuppressAsync(Guid gameId,CancellationToken ct=default)=>settings.SetAsync(Key(gameId),"true",ct);
    public Task ClearAsync(Guid gameId,CancellationToken ct=default)=>settings.RemoveAsync(Key(gameId),ct);
}
