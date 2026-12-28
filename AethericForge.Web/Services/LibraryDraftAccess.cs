using AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;

namespace AethericForge.Web.Services;

internal static class LibraryDraftAccess
{
    // Return author participant IDs, never sponsor or administrator privileges.
    internal static async Task<Guid[]> AuthorsAsync(ShellNavigation shell, IConfiguration config,
        QueryActor actor, CancellationToken ct)
    {
        if (!shell.FullCampus || !shell.HasModule(HumanOnboarding.Library) ||
            config["Campus:Journal"] is not { } path || !Path.IsPathFullyQualified(path)) return [];

        var entries = (await Journal.ReadAsync(path, ct)).Entries;
        var register = ParticipationRegister.Replay(entries);
        bool Active(Participant p) => p.Institution == HumanOnboarding.Library &&
            p.State == IdentityState.Active && p.Classification is PrincipalKind.Human or PrincipalKind.Agentic &&
            register.FindPrincipal(p.PrincipalId)?.State == IdentityState.Active;

        if (register.Resolve(new(actor.Issuer, actor.Subject))?.Id != actor.PrincipalId ||
            register.FindParticipant(actor.ParticipantId) is not { } caller ||
            caller.PrincipalId != actor.PrincipalId || !Active(caller)) return [];

        return entries.Select(e => e.Change).OfType<Admit>()
            .Where(a => a.Institution == HumanOnboarding.Library)
            .Select(a => register.FindParticipant(a.Id)!)
            .Where(p => Active(p) && (p.Id == caller.Id || p.Operator == caller.Id))
            .Select(p => p.Id).ToArray();
    }
}
