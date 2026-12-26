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
        services.AddScoped<IAuthorizationHandler, WorldParticipationHandler>();
        services.AddKeyedScoped<Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>>(
            "WorldForge.Contribute", (provider, _) => async (user, worldId, ct) =>
            {
                var authorization = provider.GetRequiredService<IAuthorizationService>();
                var operation = new Contribution(worldId, ct);
                return (await authorization.AuthorizeAsync(user, operation, "WorldForge.Contribute")).Succeeded
                    ? operation.Actor?.Principal.Id : null;
            });

        services.AddAuthorizationBuilder()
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
    public ParticipationContext? Actor { get; set; }
}

internal sealed class WorldParticipationHandler(IServiceProvider services, ICampusIdentity campus,
    ILogger<WorldParticipationHandler> logger) : AuthorizationHandler<WorldParticipationRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context,
        WorldParticipationRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return;
        if (services.GetService<ShellNavigation>() is not { FullCampus: true } shell ||
            !shell.HasModule(HumanOnboarding.Forge)) return;
        var operation = context.Resource as Contribution;
        string? world = null;
        if (requirement.Action == "Contribute")
        {
            if (!Guid.TryParseExact(operation?.World ?? context.Resource as string, "N", out var target) || target == Guid.Empty) return;
            world = target.ToString("N");
        }
        try
        {
            var identity = HumanOnboarding.Session(context.User).Identity;
            var authentication = new CampusAuthentication(identity, context.User.FindFirstValue("azp"),
                context.User.FindFirstValue("sid"), System.Diagnostics.Activity.Current?.Id ?? Guid.NewGuid().ToString());
            var actor = await campus.ResolveParticipantAsync(authentication, HumanOnboarding.Forge,
                operation?.Cancellation ?? CancellationToken.None);
            if (actor == null) return;
            var granted = await WorldGrantAuthorization.EvaluateAsync(services, logger, actor.Participant.Id, "browser",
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
