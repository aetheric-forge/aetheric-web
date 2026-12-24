using System.Security.Claims;
using System.Text.Json;
using Aetheric.Campus.Admin;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;
using AethericForge.Web.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AethericForge.Web.Tests;

public sealed class HumanOnboardingTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly Guid person = Guid.NewGuid();
    private string JournalPath => Path.Combine(root, "participation.json");
    private string Inbox => Path.Combine(root, "requests");
    private HumanOnboarding Service => new(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["Campus:Journal"] = JournalPath, ["Campus:Requests"] = Inbox }).Build(),
        new ShellNavigation(true, new HashSet<string> { "external-relations" }));

    private ClaimsPrincipal User(string subject = "human") => new(new ClaimsIdentity(
        [new("forge:issuer", "issuer"), new("sub", subject), new("forge:identity-scheme", "OpenIdConnect"),
         new("forge:person-id", person.ToString()), new(ClaimTypes.Name, "Member")], "Cookies"));

    private async Task<int> Review(string reference, int revision)
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(Inbox, reference + ".json"));
        var batch = JsonSerializer.Deserialize<Change[]>(bytes, Journal.Format)!;
        return await Administration.ApplyAsync(root, revision, batch, default);
    }

    [Fact]
    public async Task ReviewedRequestsPreserveAthenaAndResolveBothActors()
    {
        var sponsor = Guid.NewGuid();
        var member = Guid.NewGuid();
        var agent = Guid.NewGuid();
        const string office = "external-relations";
        var revision = await Administration.ApplyAsync(root, 0, [
            new RegisterPrincipal(sponsor, PrincipalKind.Human),
            new Admit(member, sponsor, office, "Sponsor", "", null, null),
            new RegisterPrincipal(agent, PrincipalKind.Agentic),
            new BindIdentity(agent, new("issuer", "athena")),
            new Admit(Guid.NewGuid(), agent, office, "Athena", "", member, member)], default);
        var service = Service;
        var user = User();
        Assert.Null((await service.ResolveAsync(user)).Principal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ResolveAsync(user, OnboardingAction.RequestAdmission));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ResolveAsync(User("athena"), OnboardingAction.Register));
        var requests = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => service.ResolveAsync(user, OnboardingAction.Register)));
        var reference = Assert.Single(requests.Select(p => p.PendingReference).Distinct())!;
        Assert.Single(Directory.GetFiles(Inbox, "*.json"));
        Assert.Null((await service.ResolveAsync(user)).Principal);
        revision = await Review(reference, revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Review(reference, revision));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ResolveAsync(user, OnboardingAction.Register));
        var pending = await service.ResolveAsync(user, OnboardingAction.RequestAdmission);
        Assert.Equal(person, pending.PersonId);
        Assert.Equal(PrincipalKind.Human, pending.Principal!.Kind);
        Assert.Empty(pending.Affiliations);
        await Review(pending.PendingReference!, revision);
        var approved = await service.ResolveAsync(user);
        Assert.Null(approved.Available);
        Assert.Null(Assert.Single(approved.Affiliations).Sponsor);

        var resolver = new CampusIdentity(JournalPath);
        Task<Resolution> Resolve(string subject, string issuer = "issuer") =>
            resolver.ResolveAsync(new(new(issuer, subject), null, null, "test"), office, default);
        Assert.Equal(ResolutionStatus.UnknownPrincipal, (await Resolve("human", "Issuer")).Status);
        var human = (await Resolve("human")).Context!;
        var athena = (await Resolve("athena")).Context!;
        Assert.Equal(approved.Principal, human.Principal);
        Assert.NotEqual(human.Principal.Id, athena.Principal.Id);
        Assert.Equal(agent, athena.Principal.Id);
        Assert.Equal(member, athena.Participant.Sponsor);
    }

    [Fact]
    public async Task InvalidSessionsAndMissingJournalFailClosed()
    {
        var ambiguous = User();
        ((ClaimsIdentity)ambiguous.Identity!).AddClaim(new("sub", "other"));
        foreach (var user in new[] { new ClaimsPrincipal(), ambiguous, User(" ") })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service.ResolveAsync(user, OnboardingAction.Register));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Service.ResolveAsync(User(), OnboardingAction.Register));
        Assert.False(Directory.Exists(Inbox));
    }

    public void Dispose() => Directory.Delete(root, true);
}
