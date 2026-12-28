using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using System.Text.Json;
using Aetheric.Campus.Admin;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;
using AethericForge.Web.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task Library_drafts_follow_the_active_operator_and_never_the_sponsor_alone()
    {
        var author = Guid.NewGuid();
        var sponsor = Guid.NewGuid();
        var op = Guid.NewGuid();
        var a = Guid.NewGuid();
        var s = Guid.NewGuid();
        var o = Guid.NewGuid();
        var shell = new ShellNavigation(true, new HashSet<string> { "library" });
        var revision = await Administration.ApplyAsync(root, 0, [
            new RegisterPrincipal(sponsor, PrincipalKind.Human), new BindIdentity(sponsor, new("issuer", "s")),
            new RegisterPrincipal(op, PrincipalKind.Human), new BindIdentity(op, new("issuer", "o")),
            new RegisterPrincipal(author, PrincipalKind.Agentic), new BindIdentity(author, new("issuer", "a")),
            new Admit(s, sponsor, "library", "Sponsor", "", null, null),
            new Admit(o, op, "library", "Operator", "", null, null),
            new Admit(a, author, "library", "Author", "", s, o)], default);
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(shell);
        builder.Configuration.AddConfiguration(Config);
        builder.Services.AddForgeAuthorization(builder.Environment, builder.Configuration);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var authors = scope.ServiceProvider.GetRequiredKeyedService<Func<QueryActor, CancellationToken, Task<Guid[]>>>("Library.DraftAuthors");
        Task<Guid[]> Allowed(Guid principal, Guid participant, string sub) =>
            authors(new(principal, participant, "issuer", sub, null, Guid.NewGuid()), default);
        var browser = scope.ServiceProvider.GetRequiredKeyedService<Func<ClaimsPrincipal, CancellationToken, Task<(Guid Caller, Dictionary<Guid, string> Authors)>>>("Library.BrowserAuthors");
        var access = await browser(User("o"), default);
        Assert.Equal(o, access.Caller);
        Assert.Equal("Operator", access.Authors[o]);
        Assert.Equal("Author", access.Authors[a]);
        Assert.DoesNotContain(a, (await browser(User("s"), default)).Authors.Keys);
        Assert.Empty((await browser(User("unregistered"), default)).Authors);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => browser(new ClaimsPrincipal(), default));
        Assert.Contains(a, await Allowed(author, a, "a"));
        Assert.Contains(a, await Allowed(op, o, "o"));
        Assert.DoesNotContain(a, await Allowed(sponsor, s, "s"));
        Assert.Empty(await Allowed(author, a, "s"));
        revision = await Administration.ApplyAsync(root, revision, [new Assign(a, s, s)], default);
        Assert.DoesNotContain(a, (await browser(User("o"), default)).Authors.Keys);
        Assert.Contains(a, (await browser(User("s"), default)).Authors.Keys);
        Assert.DoesNotContain(a, await Allowed(op, o, "o"));
        Assert.Contains(a, await Allowed(sponsor, s, "s"));
        await Administration.ApplyAsync(root, revision, [new ChangeParticipant(a,
            AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle.IdentityState.Suspended)], default);
        Assert.DoesNotContain(a, (await browser(User("s"), default)).Authors.Keys);
        Assert.Empty(await Allowed(author, a, "a"));
        Assert.DoesNotContain(a, await Allowed(sponsor, s, "s"));
    }

    [Fact]
    public async Task ForgeAccessRequiresParticipationAndCurrentGrants()
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        var unavailable = false;
        string? scoped = null;
        var canRead = false;
        var canCreate = false;
        string? allowedWorld = null;
        var checks = new List<(Guid Participant, string Action, string? World)>();
        builder.Services.AddKeyedSingleton<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
            "WorldForge.Allows", (participant, action, target, _) =>
            {
                if (unavailable) throw new InvalidOperationException("Grant store offline");
                checks.Add((participant, action, target));
                return Task.FromResult(action == "Browse" ? canRead || scoped != null :
                    action == "Read" ? canRead || (scoped != null && scoped == target) : action == "Create" ? canCreate : action == "Contribute" && target == allowedWorld);
            });
        builder.Configuration["Campus:Journal"] = JournalPath;
        builder.Configuration["Campus:Requests"] = Inbox;
        builder.Services.AddSingleton(new ShellNavigation(true, new HashSet<string> { "external-relations", "world-forge" }));
        builder.Services.AddScoped<HumanOnboarding>();
        builder.Services.AddForgeAuthorization(builder.Environment, builder.Configuration);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<HumanOnboarding>();
        var grant = scope.ServiceProvider.GetRequiredKeyedService<Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>>("WorldForge.Contribute");
        var auth = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        async Task<bool> Can(ClaimsPrincipal u, string action) =>
            (await auth.AuthorizeAsync(u, "WorldForge." + action)).Succeeded;
        ClaimsPrincipal Member(string group)
        {
            var member = User();
            ((ClaimsIdentity)member.Identity!).AddClaim(new("groups", group));
            return member;
        }
        var creator = Member("world-creator");
        var visitor = Member("/world-visitor");
        Assert.False(await Can(User(), "Read"));
        Assert.False(await Can(visitor, "Read"));
        Assert.False(await Can(creator, "Read"));
        Assert.False(await Can(creator, "Create"));
        var user = User();
        var id = Guid.NewGuid();
        var revision = await Administration.ApplyAsync(root, 0, [
            new RegisterPrincipal(id, PrincipalKind.Human), new BindIdentity(id, new("issuer", "human")),
            new Admit(Guid.NewGuid(), id, HumanOnboarding.Office, "Member", "", null, null)], default);
        var world = Guid.NewGuid().ToString("N");
        ((ClaimsIdentity)user.Identity!).AddClaim(new("groups", "/world-contributor"));
        Assert.False((await auth.AuthorizeAsync(user, world, "WorldForge.Contribute")).Succeeded);
        Assert.Null(await grant(user, world, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ResolveAsync(user, OnboardingAction.RequestAdmission, institution: "other"));
        var pending = await service.ResolveAsync(user, OnboardingAction.RequestAdmission, institution: HumanOnboarding.Forge);
        var queue = await new PrincipalRequests(builder.Configuration).ListAsync(default);
        var admission = Assert.Single(queue.Requests).Admission!;
        Assert.Equal(HumanOnboarding.Forge, admission.Institution);
        revision = await Review(pending.PendingReference!, revision);
        Assert.False(await Can(user, "Read"));
        Assert.False(await Can(User(), "Read"));
        Assert.False(await Can(creator, "Create"));
        Assert.Null(await grant(user, world, default));
        var resolve = scope.ServiceProvider.GetRequiredKeyedService<Func<ClaimsPrincipal, CancellationToken, Task<QueryActor>>>(
            "WorldForge.Caller");
        var caller = await resolve(user, default);
        Assert.Equal((id, admission.Id, "issuer", "human"), (caller.PrincipalId, caller.ParticipantId, caller.Issuer, caller.Subject));
        scoped = world;
        Assert.True(await Can(user, "Browse"));
        Assert.False(await Can(user, "Read"));
        Assert.True((await auth.AuthorizeAsync(user, world, "WorldForge.Read")).Succeeded);
        Assert.False((await auth.AuthorizeAsync(user, Guid.NewGuid().ToString("N"), "WorldForge.Read")).Succeeded);
        canCreate = true;
        Assert.False(await Can(user, "Found"));
        scoped = null;
        Assert.False(await Can(user, "Browse"));
        canRead = true;
        Assert.True(await Can(user, "Found"));
        Assert.True(await Can(User(), "Read"));
        canRead = false;
        Assert.False(await Can(visitor, "Read"));
        canRead = true;
        canCreate = true;
        var withoutGroups = User();
        Assert.True(await Can(withoutGroups, "Create"));
        Assert.Null(await grant(withoutGroups, world, default));
        allowedWorld = world;
        Assert.Equal(id, await grant(withoutGroups, world, default));
        Assert.Equal(id, await grant(user, world, default));
        Assert.Null(await grant(user, Guid.NewGuid().ToString("N"), default));
        Assert.Null(await grant(user, "bad-world", default));
        Assert.Null(await grant(user, Guid.Empty.ToString("N"), default));
        canCreate = false;
        allowedWorld = null;
        Assert.False(await Can(creator, "Create"));
        Assert.Null(await grant(user, world, default));
        canCreate = true;
        allowedWorld = world;
        unavailable = true;
        Assert.False(await Can(visitor, "Read"));
        Assert.False(await Can(creator, "Create"));
        Assert.Null(await grant(user, world, default));
        unavailable = false;
        var beforeSuspension = checks.Count;
        await Administration.ApplyAsync(root, revision, [new ChangeParticipant(admission.Id,
            AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle.IdentityState.Suspended)], default);
        Assert.False(await Can(creator, "Create"));
        Assert.False((await auth.AuthorizeAsync(user, world, "WorldForge.Contribute")).Succeeded);
        Assert.Null(await grant(user, world, default));
        Assert.False(await Can(visitor, "Read"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => resolve(user, default));
        Assert.Equal(beforeSuspension, checks.Count);
        Assert.NotEmpty(checks);
        Assert.All(checks, check => Assert.Equal(admission.Id, check.Participant));
        Assert.Contains((admission.Id, "Contribute", world), checks);
    }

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

    private IConfiguration Config => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["Campus:Journal"] = JournalPath, ["Campus:Requests"] = Inbox,
            ["Campus:ReviewSocket"] = Path.Combine(root, "review.sock") }).Build();

    [Theory]
    [InlineData("/forge-admins", true)]
    [InlineData("forge-admins", true)]
    [InlineData("/other/forge-admins", false)]
    [InlineData("/forge-admin", false)]
    [InlineData("/campus-member", false)]
    public async Task RootAdministrationNeedsNoParticipantOrGrantStore(string group, bool allowed)
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Configuration["Campus:RequireMemberRole"] = "true";
        builder.Services.AddForgeAuthorization(builder.Environment, builder.Configuration);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var user = User();
        ((ClaimsIdentity)user.Identity!).AddClaim(new("groups", group));
        ((ClaimsIdentity)user.Identity!).AddClaim(new("realm_access", """{"roles":["forge-admin","forge-admins"]}""", "JSON"));
        foreach (var policy in new[] { "ForgeAdministrator", "ExternalRelations.Administrator", "WorldForge.Administer" })
        {
            Assert.Equal(allowed, (await auth.AuthorizeAsync(user, policy)).Succeeded);
            Assert.False((await auth.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity(user.Claims)), policy)).Succeeded);
        }
    }

    [Fact]
    public async Task OnlyAdministratorModeCanReview()
    {
        var services = new ServiceCollection().AddLogging().AddAuthorizationCore(options =>
            options.AddPolicy(ForgeAuthorizationExtensions.AdministratorPolicy, p => p.RequireClaim("admin")));
        using var provider = services.BuildServiceProvider();
        var review = new PrincipalReview(Config, new(true, new HashSet<string>()),
            provider.GetRequiredService<IAuthorizationService>());
        var context = new DefaultHttpContext { User = User() };
        var decision = new PrincipalDecision("test", "", 0, ReviewAction.BindHuman, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => review.ListAsync(context));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => review.SubmitAsync(context, decision));
        ((ClaimsIdentity)context.User.Identity!).AddClaim(new("admin", "yes"));
        context.Request.Headers.Cookie = "ViewAsUser=1";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => review.ListAsync(context));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => review.SubmitAsync(context, decision));
    }

    [Fact]
    public async Task BindSponsorWithoutCreatingAnotherHumanAndApproveOffice()
    {
        var human = Guid.NewGuid();
        var sponsor = Guid.NewGuid();
        var agent = Guid.NewGuid();
        var athena = Guid.NewGuid();
        await Administration.ApplyAsync(root, 0, [
            new RegisterPrincipal(human, PrincipalKind.Human),
            new Admit(sponsor, human, "applewood", "Sponsor", "", null, null),
            new RegisterPrincipal(agent, PrincipalKind.Agentic),
            new BindIdentity(agent, new("issuer", "athena")),
            new Admit(athena, agent, "applewood", "Athena", "", sponsor, sponsor)], default);
        var store = new PrincipalRequests(Config);
        await Service.ResolveAsync(User(), OnboardingAction.Register);
        var queue = await store.ListAsync(default);
        var item = Assert.Single(queue.Requests);
        Assert.Equal("Athena", Assert.Single(Assert.Single(queue.Candidates).SponsoredAgents));
        var reviewer = new ExternalIdentity("issuer", "human");
        var bind = new PrincipalDecision(item.Reference, item.Digest, queue.Revision, ReviewAction.BindHuman, human);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.DecideAsync(bind with { Target = agent }, reviewer, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DecideAsync(bind with { Digest = "" }, reviewer, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DecideAsync(bind with { Revision = 0 }, reviewer, default));
        await store.DecideAsync(bind, reviewer, default);
        var journal = await Journal.ReadAsync(JournalPath, default);
        Assert.Equal(6, journal.Entries.Length);
        Assert.Equal(new BindIdentity(human, reviewer), journal.Entries.Last().Change);
        var register = ParticipationRegister.Replay(journal.Entries);
        Assert.Equal(sponsor, register.FindParticipant(athena)!.Sponsor);
        Assert.Equal(sponsor, register.FindParticipant(athena)!.Operator);
        Assert.Equal(human, (await Service.ResolveAsync(User())).Principal!.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DecideAsync(bind, reviewer, default));
        await Service.ResolveAsync(User(), OnboardingAction.RequestAdmission);
        queue = await store.ListAsync(default);
        Assert.Empty(queue.Candidates);
        item = Assert.Single(queue.Requests);
        await store.DecideAsync(new(item.Reference, item.Digest, queue.Revision, ReviewAction.AdmitHuman, null), reviewer, default);
        Assert.Equal(2, (await Service.ResolveAsync(User())).Affiliations.Length);
    }

    [Fact]
    public async Task DeclineAllowsNewSubmissionButInvalidatesOldDecision()
    {
        await Administration.ApplyAsync(root, 0, [new RegisterPrincipal(Guid.NewGuid(), PrincipalKind.Service)], default);
        var store = new PrincipalRequests(Config);
        var reviewer = new ExternalIdentity("issuer", "admin");
        await Service.ResolveAsync(User(), OnboardingAction.Register);
        var first = Assert.Single((await store.ListAsync(default)).Requests);
        var decline = new PrincipalDecision(first.Reference, first.Digest, 1, ReviewAction.Decline, null);
        await store.DecideAsync(decline, reviewer, default);
        Assert.True((await Service.ResolveAsync(User())).Declined);
        Assert.Single((await Journal.ReadAsync(JournalPath, default)).Entries);
        await Service.ResolveAsync(User(), OnboardingAction.Register);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DecideAsync(decline, reviewer, default));
        var second = Assert.Single((await store.ListAsync(default)).Requests);
        await store.DecideAsync(decline with { Digest = second.Digest, Action = ReviewAction.CreateHuman }, reviewer, default);
        Assert.Equal(PrincipalKind.Human, (await Service.ResolveAsync(User())).Principal!.Kind);
    }

    [Fact]
    public async Task ConcurrentAgentAdmissionsAppendOnlyOnce()
    {
        var human = Guid.NewGuid();
        var agent = Guid.NewGuid();
        var sponsor = Guid.NewGuid();
        var revision = await Administration.ApplyAsync(root, 0, [
            new RegisterPrincipal(human, PrincipalKind.Human),
            new Admit(sponsor, human, HumanOnboarding.Forge, "Sponsor", "", null, null),
            new RegisterPrincipal(agent, PrincipalKind.Agentic)], default);
        var admission = new AgentAdmission(revision, agent, HumanOnboarding.Forge, "Agent", sponsor, null);
        Task<Guid> Submit() => new PrincipalRequests(Config).AdmitAgentAsync(admission, new("issuer", "reviewer"), default);
        var submissions = new[] { Submit(), Submit() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.WhenAll(submissions));
        var id = Assert.Single(submissions.Where(t => t.IsCompletedSuccessfully)).Result;
        var journal = await Journal.ReadAsync(JournalPath, default);
        Assert.Equal(revision + 1, journal.Entries.Length);
        Assert.Equal(id, Assert.IsType<Admit>(journal.Entries.Last().Change).Id);
        Assert.Contains("reviewer", journal.Entries.Last().Administrator);
    }

    [Theory]
    [InlineData(HumanOnboarding.Forge)]
    [InlineData(HumanOnboarding.Library)]
    public async Task SingleInstitutionCampusAdmitsHumanAndSponsoredAgentThroughReviewer(string institution)
    {
        if (!OperatingSystem.IsLinux()) return;
        var human = Guid.NewGuid();
        var agent = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        await Administration.ApplyAsync(root, 0, [
            new RegisterPrincipal(human, PrincipalKind.Human), new BindIdentity(human, new("issuer", "human")),
            new Admit(foreign, human, "other", "Human", "", null, null),
            new RegisterPrincipal(agent, PrincipalKind.Agentic), new BindIdentity(agent, new("issuer", "agent"))], default);
        var shell = new ShellNavigation(true, new HashSet<string> { institution });
        var context = new DefaultHttpContext { User = User() };
        ((ClaimsIdentity)context.User.Identity!).AddClaim(new("groups", ForgeAuthorizationExtensions.AdministratorGroup));
        await new HumanOnboarding(Config, shell).ResolveAsync(context.User, OnboardingAction.RequestAdmission, institution: institution);
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        builder.Configuration.AddConfiguration(Config);
        builder.Services.AddSingleton(shell);
        Guid approved = Guid.Empty;
        builder.Services.AddKeyedSingleton<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
            "WorldForge.Allows", (participant, action, _, _) =>
                Task.FromResult(participant == approved && action == "Contribute"));
        builder.Services.AddForgeAuthorization(builder.Environment, builder.Configuration);
        await using var app = PrincipalReviewer.Build(builder);
        await app.StartAsync();
        try
        {
            using var scope = app.Services.CreateScope();
            var auth = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
            var review = new PrincipalReview(Config, shell, auth);
            var disabled = new PrincipalReview(Config, new(true, new HashSet<string> { HumanOnboarding.Office }), auth);
            Assert.True(await review.SupportsAgentsAsync(context));
            var queue = await review.ListAsync(context);
            var request = Assert.Single(queue.Requests);
            var decision = new PrincipalDecision(request.Reference, request.Digest, queue.Revision, ReviewAction.AdmitHuman, null);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => disabled.SubmitAsync(context, decision));
            await review.SubmitAsync(context, decision);
            queue = await review.ListAsync(context);
            var sponsor = request.Admission!.Id;
            var admission = new AgentAdmission(queue.Revision, Assert.Single(queue.Agents).Id, institution, "Agent", sponsor, sponsor);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => disabled.AdmitAgentAsync(context, admission));
            context.Request.Headers.Cookie = "ViewAsUser=1";
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => review.AdmitAgentAsync(context, admission));
            context.Request.Headers.Cookie = "";
            var before = await File.ReadAllBytesAsync(JournalPath);
            foreach (var bad in new[] { admission with { Sponsor = foreign }, admission with { Operator = foreign },
                admission with { Sponsor = Guid.Empty }, admission with { PrincipalId = human } })
                await Assert.ThrowsAsync<HttpRequestException>(() => review.AdmitAgentAsync(context, bad));
            Assert.Equal(before, await File.ReadAllBytesAsync(JournalPath));

            var user = User("agent");
            var world = Guid.NewGuid().ToString("N");
            var grant = scope.ServiceProvider.GetRequiredKeyedService<Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>>("WorldForge.Contribute");
            ((ClaimsIdentity)user.Identity!).AddClaim(new("groups", "world-contributor"));
            Assert.Null(await grant(user, world, default));
            var id = await review.AdmitAgentAsync(context, admission);
            Assert.Null(await grant(user, world, default));
            approved = id;
            Assert.Equal<Guid?>(institution == HumanOnboarding.Forge ? agent : null, await grant(user, world, default));
            Assert.False((await auth.AuthorizeAsync(user, "WorldForge.Create")).Succeeded);
            ((ClaimsIdentity)user.Identity!).AddClaim(new("groups", "world-creator"));
            Assert.False((await auth.AuthorizeAsync(user, "WorldForge.Create")).Succeeded);
            var latest = await review.ListAsync(context);
            Assert.Equal(queue.Revision + 1, latest.Revision);
            var member = Assert.Single(Assert.Single(latest.Agents).Memberships);
            Assert.Equal(institution, member.Institution);
            Assert.Equal(id, member.Id);
            Assert.Equal(sponsor, member.Sponsor);
            Assert.Equal(sponsor, member.Operator);
            await Assert.ThrowsAsync<HttpRequestException>(() => review.AdmitAgentAsync(context, admission));
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                review.AdmitAgentAsync(context, admission with { Revision = latest.Revision }));
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task AdministratorCanBindOwnRequestThroughPrivateReviewerSocket()
    {
        if (!OperatingSystem.IsLinux()) return;
        var human = Guid.NewGuid();
        await Administration.ApplyAsync(root, 0, [new RegisterPrincipal(human, PrincipalKind.Human)], default);
        var context = new DefaultHttpContext { User = User() };
        ((ClaimsIdentity)context.User.Identity!).AddClaim(new("admin", "yes"));
        await Service.ResolveAsync(context.User, OnboardingAction.Register);
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        builder.Configuration.AddConfiguration(Config);
        var webServices = new ServiceCollection().AddLogging().AddAuthorizationCore(options =>
            options.AddPolicy(ForgeAuthorizationExtensions.AdministratorPolicy, p => p.RequireClaim("admin")));
        await using var app = PrincipalReviewer.Build(builder);
        await app.StartAsync();
        try
        {
            using var web = webServices.BuildServiceProvider();
            var review = new PrincipalReview(Config, new(true, new HashSet<string>()),
                web.GetRequiredService<IAuthorizationService>());
            var queue = await review.ListAsync(context);
            var request = Assert.Single(queue.Requests);
            Assert.True(File.Exists(Config["Campus:ReviewSocket"]));
            await review.SubmitAsync(context, new(request.Reference, request.Digest, queue.Revision,
                ReviewAction.BindHuman, human));
            Assert.Empty((await review.ListAsync(context)).Requests);
            Assert.Equal(human, (await Service.ResolveAsync(context.User)).Principal!.Id);
        }
        finally { await app.StopAsync(); }
    }
}
