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

        static bool Member(ClaimsPrincipal user, string group) =>
            user.HasClaim("groups", group) || user.HasClaim("groups", "/" + group);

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
                .RequireAssertion(context => !configuration.GetValue<bool>("WorldForge:RequireVisitorGroup")
                    || Member(context.User, "world-visitor") || Member(context.User, "world-creator")
                    || Member(context.User, "world-contributor")))
            .AddPolicy("WorldForge.Create", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => Member(context.User, "world-creator"))
                .AddRequirements(new WorldParticipationRequirement()))
            .AddPolicy("WorldForge.Contribute", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => Guid.TryParseExact(context.Resource is Contribution operation
                        ? operation.World : context.Resource as string, "N", out _)
                    && Member(context.User, "world-contributor"))
                .AddRequirements(new WorldParticipationRequirement()))
            .AddPolicy(AdministratorPolicy, policy => policy.RequireAssertion(Administrator))
            .AddPolicy("ExternalRelations.Administrator", policy =>
                policy.RequireAuthenticatedUser().RequireAssertion(Administrator));

        return services;
    }

    private static bool HasAdministratorGroup(ClaimsPrincipal user) =>
        user.FindAll("groups").Any(claim =>
            string.Equals(claim.Value, AdministratorGroup, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(claim.Value, AdministratorGroup.TrimStart('/'), StringComparison.OrdinalIgnoreCase));

    private static bool IsDevelopmentAdministrator(ClaimsPrincipal user, IReadOnlyCollection<string> subjects)
    {
        var subject = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return subject is not null && subjects.Contains(subject, StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed class WorldParticipationRequirement : IAuthorizationRequirement;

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
        if (context.User.Identity?.IsAuthenticated != true ||
            services.GetService<ShellNavigation>() is not { FullCampus: true } shell ||
            !shell.HasModule(HumanOnboarding.Forge)) return;
        var operation = context.Resource as Contribution;
        try
        {
            var identity = HumanOnboarding.Session(context.User).Identity;
            var authentication = new CampusAuthentication(identity, context.User.FindFirstValue("azp"),
                context.User.FindFirstValue("sid"), System.Diagnostics.Activity.Current?.Id ?? Guid.NewGuid().ToString());
            var actor = await campus.ResolveParticipantAsync(authentication, HumanOnboarding.Forge,
                operation?.Cancellation ?? CancellationToken.None);
            if (actor == null) return;
            if (operation != null) operation.Actor = actor;
            context.Succeed(requirement);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Unable to verify World Forge participation");
        }
    }
}
