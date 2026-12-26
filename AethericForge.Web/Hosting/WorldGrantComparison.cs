namespace AethericForge.Web.Hosting;

internal static class WorldGrantComparison
{
    // The plugin owns all role and scope semantics. Never fall back to a principal ID.
    public static async Task<bool?> EvaluateAsync(IServiceProvider services, ILogger logger, Guid participant,
        string channel, string action, string? world, bool? legacy, CancellationToken ct)
    {
        try
        {
            var allows = services.GetRequiredKeyedService<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
                "WorldForge.Allows");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var granted = await allows(participant, action, world, timeout.Token);
            if (legacy.HasValue)
                logger.LogInformation("World Forge {Channel} {Action} grant comparison LegacyAllowed={LegacyAllowed} GrantAllowed={GrantAllowed}",
                    channel, action, legacy.Value, granted);
            return granted;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("World Forge {Channel} {Action} grant lookup unavailable", channel, action);
            return null;
        }
    }
}
