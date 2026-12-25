using System.Security.Claims;
using System.Text.Json;
using Aetheric.Provisioning.Persistence;
using AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;

namespace AethericForge.Web.Services;

public enum OnboardingAction { Register, RequestAdmission }

public sealed record InstitutionalProfile(Guid PersonId, Principal? Principal, Participant[] Affiliations,
    OnboardingAction? Available, string? PendingReference, bool ReviewUnavailable = false, bool Declined = false);

public sealed class HumanOnboarding(IConfiguration configuration, ShellNavigation shell)
{
    public const string Office = "external-relations";

    public const string Forge = "world-forge";

    public async Task<Guid?> ContributorAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!shell.FullCampus || !shell.HasModule(Forge)) return null;
        var (external, _) = Session(user);
        var path = configuration["Campus:Journal"];
        if (path == null || !Path.IsPathFullyQualified(path)) return null;
        var register = ParticipationRegister.Replay((await Journal.ReadAsync(path, ct)).Entries);
        return register.Resolve(external) is { Kind: PrincipalKind.Human, State: IdentityState.Active } p
            && register.FindParticipation(p.Id, Forge) is { State: IdentityState.Active } ? p.Id : null;
    }

    internal static (ExternalIdentity Identity, Guid Person) Session(ClaimsPrincipal user)
    {
        if (user.Identities.ToArray() is not [ { IsAuthenticated: true } identity ])
            throw new UnauthorizedAccessException();

        string Single(string type) => identity.FindAll(type).ToArray() is [var claim] &&
            !string.IsNullOrWhiteSpace(claim.Value) ? claim.Value : throw new UnauthorizedAccessException();

        var external = new ExternalIdentity(Single("forge:issuer"), Single("sub"));
        if (Single("forge:identity-scheme") != "OpenIdConnect" ||
            !Guid.TryParse(Single("forge:person-id"), out var person) || person == Guid.Empty)
            throw new UnauthorizedAccessException();
        return (external, person);
    }

    public async Task<InstitutionalProfile> ResolveAsync(ClaimsPrincipal user,
        OnboardingAction? submit = null, CancellationToken ct = default, string institution = Office)
    {
        if (!shell.FullCampus || institution is not (Office or Forge)) throw new UnauthorizedAccessException();
        var (external, person) = Session(user);

        var path = configuration["Campus:Journal"];
        if (path == null || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Missing participation journal.");

        var register = ParticipationRegister.Replay((await Journal.ReadAsync(path, ct)).Entries);
        var principal = register.Resolve(external);
        Participant[] affiliations = principal == null ? [] : register.ForPrincipal(principal.Id).ToArray();
        OnboardingAction? available = principal switch
        {
            null => OnboardingAction.Register,
            { Kind: PrincipalKind.Human, State: IdentityState.Active } when shell.HasModule(institution)
                && affiliations.All(p => p.Institution != institution) => OnboardingAction.RequestAdmission,
            _ => null
        };
        if (submit != null && submit != available) throw new UnauthorizedAccessException();
        if (available == null) return new(person, principal, affiliations, null, null);

        var directory = configuration["Campus:Requests"];
        if (directory == null || !Path.IsPathFullyQualified(directory))
        {
            if (submit != null) throw new InvalidOperationException("Missing review directory.");
            return new(person, principal, affiliations, null, null, ReviewUnavailable: true);
        }

        // This inbox contains proposals only. Only the reviewer or offline Campus Admin can update the register.
        var files = new FileStorage(directory);
        var key = principal == null ? JsonSerializer.Serialize(external) : $"{principal.Id:D}/{institution}";
        var request = files.PathFor(key, ".json");
        if (submit != null)
        {
            await using var lease = await FileStorage.LockAsync(files.PathFor(key, ".lock"), ct);
            if (!File.Exists(request))
            {
                var id = Guid.NewGuid();
                Change[] changes = principal == null
                    ? [new RegisterPrincipal(id, PrincipalKind.Human), new BindIdentity(id, external)]
                    : [new Admit(id, principal.Id, institution,
                        string.IsNullOrWhiteSpace(user.Identity!.Name) ? $"Human {person:D}" : user.Identity!.Name,
                        "", null, null)];
                await FileStorage.WriteAsync(request, JsonSerializer.SerializeToUtf8Bytes(changes, Journal.Format), ct);
            }
        }

        return new(person, principal, affiliations, available,
            File.Exists(request) ? Path.GetFileNameWithoutExtension(request) : null,
            Declined: !File.Exists(request) && File.Exists(request + ".declined"));
    }
}
