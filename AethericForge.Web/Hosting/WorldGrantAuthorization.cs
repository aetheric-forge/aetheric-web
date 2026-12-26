namespace AethericForge.Web.Hosting;

internal static class WorldGrantAuthorization
{
    // The plugin owns all role and scope semantics. Never fall back to a principal ID.
    public static async Task<bool> EvaluateAsync(IServiceProvider services, ILogger logger, Guid participant,
        string channel, string action, string? world, CancellationToken ct)
    {
        try
        {
            var allows = services.GetRequiredKeyedService<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
                "WorldForge.Allows");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            return await allows(participant, action, world, timeout.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("World Forge {Channel} {Action} grant lookup unavailable", channel, action);
            return false;
        }
    }
}
