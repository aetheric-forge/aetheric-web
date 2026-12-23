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

        services.AddAuthorizationBuilder()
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
