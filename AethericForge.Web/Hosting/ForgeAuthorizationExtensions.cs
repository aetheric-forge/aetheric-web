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

        services.AddScoped<IAuthorizationHandler, WorldCreatorHandler>();
        services.AddKeyedScoped<Func<ClaimsPrincipal, string, CancellationToken, Task<Guid?>>>(
            "WorldForge.Contribute", (provider, _) => async (user, worldId, ct) =>
            {
                var authorization = provider.GetRequiredService<IAuthorizationService>();
                if (!(await authorization.AuthorizeAsync(user, worldId, "WorldForge.Contribute")).Succeeded)
                    return null;
                return await provider.GetRequiredService<AethericForge.Web.Services.HumanOnboarding>()
                    .ContributorAsync(user, ct);
            });

        services.AddAuthorizationBuilder()
            .AddPolicy("WorldForge.Read", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => !configuration.GetValue<bool>("WorldForge:RequireVisitorGroup")
                    || Member(context.User, "world-visitor") || Member(context.User, "world-creator")
                    || Member(context.User, "world-contributor")))
            .AddPolicy("WorldForge.Create", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => Member(context.User, "world-creator"))
                .AddRequirements(new WorldCreatorRequirement()))
            .AddPolicy("WorldForge.Contribute", policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(context => context.Resource is string world && Guid.TryParseExact(world, "N", out _)
                    && Member(context.User, "world-contributor")))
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

internal sealed class WorldCreatorRequirement : IAuthorizationRequirement;

// Keep journal access scoped to World Forge. Other shells may not register onboarding.
internal sealed class WorldCreatorHandler(IServiceProvider services, ILogger<WorldCreatorHandler> logger)
    : AuthorizationHandler<WorldCreatorRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, WorldCreatorRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            services.GetService<AethericForge.Web.Services.HumanOnboarding>() is not { } onboarding) return;
        try
        {
            if (await onboarding.ContributorAsync(context.User, CancellationToken.None) is Guid id && id != Guid.Empty)
                context.Succeed(requirement);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to verify World Forge participation");
        }
    }
}
