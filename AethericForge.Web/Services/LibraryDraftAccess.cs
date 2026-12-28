using System.Security.Claims;
using AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;

namespace AethericForge.Web.Services;

internal static class LibraryDraftAccess
{
    internal static async Task<Guid[]> AuthorsAsync(ShellNavigation shell, IConfiguration config,
        QueryActor actor, CancellationToken ct)
    {
        var access = await ResolveAsync(shell, config, new(actor.Issuer, actor.Subject), actor, ct);
        return access.Authors.Keys.ToArray();
    }

    internal static Task<(Guid Caller, Dictionary<Guid, string> Authors)> BrowserAsync(
        ShellNavigation shell, IConfiguration config, ClaimsPrincipal user, CancellationToken ct) =>
        ResolveAsync(shell, config, HumanOnboarding.Session(user).Identity, null, ct);

    private static async Task<(Guid Caller, Dictionary<Guid, string> Authors)> ResolveAsync(
        ShellNavigation shell, IConfiguration config, ExternalIdentity identity, QueryActor? actor, CancellationToken ct)
    {
        if (!shell.FullCampus || !shell.HasModule(HumanOnboarding.Library) ||
            config["Campus:Journal"] is not { } path || !Path.IsPathFullyQualified(path)) return (Guid.Empty, []);

        var entries = (await Journal.ReadAsync(path, ct)).Entries;
        var register = ParticipationRegister.Replay(entries);
        bool Active(Participant p) => p.Institution == HumanOnboarding.Library &&
            p.State == IdentityState.Active && p.Classification is PrincipalKind.Human or PrincipalKind.Agentic &&
            register.FindPrincipal(p.PrincipalId)?.State == IdentityState.Active;

        if (register.Resolve(identity) is not { } principal ||
            register.FindParticipation(principal.Id, HumanOnboarding.Library) is not { } caller ||
            !Active(caller) || actor != null && (principal.Id != actor.PrincipalId || caller.Id != actor.ParticipantId))
            return (Guid.Empty, []);

        var authors = entries.Select(e => e.Change).OfType<Admit>()
            .Where(a => a.Institution == HumanOnboarding.Library)
            .Select(a => register.FindParticipant(a.Id)!)
            .Where(p => Active(p) && (p.Id == caller.Id || p.Operator == caller.Id))
            .ToDictionary(p => p.Id, p => p.DisplayName);
        return (caller.Id, authors);
    }
}
