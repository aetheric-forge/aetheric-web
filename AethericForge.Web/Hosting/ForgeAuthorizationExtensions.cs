using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using CampusAuthentication = AethericForge.Runtime.Institutions.Campus.Participation.Authentication;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace AethericForge.Web.Hosting;

public static class ForgeAuthorizationExtensions
{
    public const string AdministratorPolicy = "ForgeAdministrator";
    public const string AdministratorGroup = "/forge-admins";

    public static IServiceCollection AddForgeAuthorization(
        this IServiceCollection services,
        IWebHostEnvironment environment,
        IConfiguration configuration)
    {
        var developmentAdministrators = environment.IsDevelopment()
            ? configuration.GetSection("Membership:DevelopmentAdministratorSubjects").Get<string[]>() ?? []
            : [];

        bool Administrator(AuthorizationHandlerContext context) =>
                HasAdministratorGroup(context.User) ||
                IsDevelopmentAdministrator(context.User, developmentAdministrators);

        services.TryAddScoped<ICampusIdentity>(_ => new CampusIdentity(
            configuration["Campus:Journal"] is { } path && Path.IsPathFullyQualified(path) ? path : null));
        services.AddKeyedScoped<Func<ClaimsPrincipal, CancellationToken, Task<(Guid Caller, Dictionary<Guid, string> Authors)>>>(
            "Library.BrowserAuthors", (sp, _) => (user, ct) =>
                LibraryDraftAccess.BrowserAsync(sp.GetRequiredService<ShellNavigation>(), configuration, user, ct));
        services.AddKeyedScoped<Func<QueryActor, CancellationToken, Task<Guid[]>>>(
            "Library.DraftAuthors", (sp, _) => (actor, ct) =>
                LibraryDraftAccess.AuthorsAsync(sp.GetRequiredService<ShellNavigation>(), configuration, actor, ct));
        services.AddScoped<IAuthorizationHandler, WorldParticipationHandler>();
        services.AddKeyedScoped<Func<ClaimsPrincipal, CancellationToken, Task<QueryActor>>>(
            "WorldForge.Caller", (sp, _) => async (user, ct) =>
            {
                if (sp.GetService<ShellNavigation>() is not { FullCampus: true } shell ||
                    !shell.HasModule(HumanOnboarding.Forge)) throw new UnauthorizedAccessException();
                var identity = HumanOnboarding.Session(user).Identity;
                var correlation = Guid.NewGuid();
                var authentication = new CampusAuthentication(identity, user.FindFirstValue("azp"),
                    user.FindFirstValue("sid"), correlation.ToString("D"));
                var actor = await sp.GetRequiredService<ICampusIdentity>()
                    .ResolveParticipantAsync(authentication, HumanOnboarding.Forge, ct)
                    ?? throw new UnauthorizedAccessException();
                return new(actor.Principal.Id, actor.Participant.Id, identity.Issuer, identity.Subject,
                    actor.Authentication.Client, correlation);
            });
        services.AddKeyedScoped<Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>>(
            "WorldForge.Contribute", (provider, _) => async (user, worldId, ct) =>
            {
                var authorization = provider.GetRequiredService<IAuthorizationService>();
                var operation = new Contribution(worldId, ct);
                return (await authorization.AuthorizeAsync(user, operation, "WorldForge.Contribute")).Succeeded
                    ? operation.Actor?.PrincipalId : null;
            });

        services.AddAuthorizationBuilder()
            .AddPolicy("WorldForge.Browse", policy => policy.RequireAuthenticatedUser()
                .AddRequirements(new WorldParticipationRequirement("Browse")))
            .AddPolicy("WorldForge.Found", policy => policy.RequireAuthenticatedUser()
                .AddRequirements(new WorldParticipationRequirement("Read"), new WorldParticipationRequirement("Create")))
            .AddPolicy("WorldForge.Read", policy => policy.RequireAuthenticatedUser()
                .AddRequirements(new WorldParticipationRequirement("Read")))
            .AddPolicy("WorldForge.Create", policy => policy.RequireAuthenticatedUser()
                .AddRequirements(new WorldParticipationRequirement("Create")))
            .AddPolicy("WorldForge.Contribute", policy => policy.RequireAuthenticatedUser()
                .AddRequirements(new WorldParticipationRequirement("Contribute")))
            .AddPolicy(AdministratorPolicy, policy => policy.RequireAuthenticatedUser().RequireAssertion(Administrator))
            .AddPolicy("WorldForge.Administer", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => HasAdministratorGroup(context.User)))
            .AddPolicy("ExternalRelations.Administrator", policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(Administrator));

        return services;
    }

    internal static bool HasAdministratorGroup(ClaimsPrincipal? user) =>
        user?.Identities.ToArray() is [{ IsAuthenticated: true } identity] &&
        identity.FindAll("groups").Any(claim => claim.Value is AdministratorGroup or "forge-admins");

    private static bool IsDevelopmentAdministrator(ClaimsPrincipal user, IReadOnlyCollection<string> subjects)
    {
        var subject = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return subject is not null && subjects.Contains(subject, StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed record WorldParticipationRequirement(string Action) : IAuthorizationRequirement;

internal sealed class Contribution(string world, CancellationToken cancellation)
{
    public string World { get; } = world;
    public CancellationToken Cancellation { get; } = cancellation;
    public QueryActor? Actor { get; set; }
}

internal sealed class WorldParticipationHandler(IServiceProvider services,
    ILogger<WorldParticipationHandler> logger) : AuthorizationHandler<WorldParticipationRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context,
        WorldParticipationRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return;
        var operation = context.Resource as Contribution;
        string? world = null;
        if (requirement.Action == "Contribute" || requirement.Action == "Read" && context.Resource is string)
        {
            world = operation?.World ?? context.Resource as string;
            if (!Guid.TryParseExact(world, "N", out var target) || target == Guid.Empty || world != target.ToString("N"))
                return;
        }
        try
        {
            var resolve = services.GetRequiredKeyedService<Func<ClaimsPrincipal, CancellationToken, Task<QueryActor>>>(
                "WorldForge.Caller");
            var actor = await resolve(context.User, operation?.Cancellation ?? CancellationToken.None);
            var granted = await WorldGrantAuthorization.EvaluateAsync(services, logger, actor.ParticipantId, "browser",
                requirement.Action, world,
                operation?.Cancellation ?? CancellationToken.None);
            if (!granted) return;
            if (operation != null) operation.Actor = actor;
            context.Succeed(requirement);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Unable to verify World Forge participation");
        }
    }
}
