using System.Security.Claims;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Grpc.Core;
using Institutional.Transport.V1;
using Microsoft.IdentityModel.Tokens;

namespace AethericForge.Web.Hosting.Modules;

public sealed record ModuleQueries(IReadOnlyDictionary<string, InstitutionQuery> Queries);

public static class ModuleQueryHosting
{
    public const string Scheme = "CampusModuleQuery";

    public static void AddModuleQueries(this IServiceCollection services, IConfiguration configuration)
    {
        var keycloak = InstitutionServiceConfiguration.Resolve(configuration, "Registry", "Keycloak").GetSection("Keycloak");
        var issuer = $"{keycloak["Authority"]?.TrimEnd('/')}/realms/{keycloak["Realm"]}";
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            string.IsNullOrWhiteSpace(keycloak["Realm"])) throw new InvalidOperationException("Invalid institution issuer.");
        services.AddGrpc();
        services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.Authority = issuer;
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = issuer, ValidAudience = "campus-institutions",
                IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidateIssuerSigningKey = true, ClockSkew = TimeSpan.Zero
            };
        });
        var compareMember = configuration.GetValue<bool>("Campus:CompareMemberRole");
        var requireMember = configuration.GetValue<bool>("Campus:RequireMemberRole");
        services.AddAuthorizationBuilder().AddPolicy(Scheme, policy => policy
            .AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser()
            .RequireAssertion(context =>
            {
                if (context.User.Identities.ToArray() is not [var identity]) return false;
                if (ForgeAuthorizationExtensions.HasAdministratorGroup(context.User)) return true;
                var roles = RealmRoles.Read(identity);
                if (!roles.Contains("campus:identity:read", StringComparer.Ordinal)) return false;
                var member = roles.Contains("campus-member", StringComparer.Ordinal);
                if (compareMember && !member && context.Resource is HttpContext http)
                    http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Campus.Entry")
                        .LogWarning("institution query identity permission without campus-member");
                return !requireMember || member;
            }));
    }

    public static void MapModuleQueries(this WebApplication app) =>
        app.MapGrpcService<ModuleQueryService>().RequireAuthorization(Scheme);
}

public sealed class ModuleQueryService(ShellNavigation shell, ICampusIdentity campus, IServiceProvider services,
    IConfiguration configuration, ILogger<ModuleQueryService> logger)
    : InstitutionalWorkflow.InstitutionalWorkflowBase
{
    public override Task<Reply> Discover(Request request, ServerCallContext context) =>
        Run(request, context, discover: true);

    public override Task<Reply> Query(Request request, ServerCallContext context) =>
        Run(request, context, discover: false);

    public override Task<Reply> Execute(Request request, ServerCallContext context) =>
        throw Denied();

    private static RpcException Denied() => new(new Status(StatusCode.PermissionDenied, "Denied"));

    private async Task<Reply> Run(Request request, ServerCallContext context, bool discover)
    {
        if (!Guid.TryParseExact(request.Correlation, "D", out var correlation) || correlation == Guid.Empty ||
            request.CommandJson.Length != 0 || discover != (request.Capability.Length == 0))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid request"));

        var id = request.Institution;
        if (!shell.FullCampus || !shell.HasModule(id) ||
            services.GetKeyedService<ModuleQueries>(id) is not { } module) throw Denied();
        var user = context.GetHttpContext().User;
        if (user.Identities.ToArray() is not [{ IsAuthenticated: true } identity] ||
            identity.FindAll("sub").ToArray() is not [var subject] ||
            identity.FindAll("iss").ToArray() is not [var issuer]) throw Denied();
        var ct = context.CancellationToken;
        var actor = await campus.ResolveParticipantAsync(new(new(issuer.Value, subject.Value),
            user.FindFirstValue("azp"), user.FindFirstValue("sid"), request.Correlation), id, ct) ?? throw Denied();
        var roles = RealmRoles.Read(identity);
        if (id == "world-forge" && (discover || request.Capability == "world-forge.worlds") &&
            (configuration.GetValue<bool>("WorldForge:CompareReadParticipation") ||
             configuration.GetValue<bool>("WorldForge:CompareGrants")) &&
            module.Queries.Values.Any(q => q.Definition.Name == "worlds" && q.Permission == "campus:world:read"))
        {
            if (configuration.GetValue<bool>("WorldForge:CompareGrants"))
                await WorldGrantComparison.EvaluateAsync(services, logger, actor.Participant.Id,
                    discover ? "discovery" : "query", "Read", null,
                    roles.Contains("campus:world:read", StringComparer.Ordinal), ct);
            // Only reached after active participation has been resolved. Never invoke the query for comparison.
            logger.LogInformation("World Forge catalogue {Operation} comparison LegacyAllowed={LegacyAllowed} ActiveParticipant={ActiveParticipant}",
                discover ? "discovery" : "query", roles.Contains("campus:world:read", StringComparer.Ordinal), true);
        }
        var available = module.Queries.Values.Where(q => roles.Contains(q.Permission, StringComparer.Ordinal));
        string Name(InstitutionQuery q) => $"{id}.{q.Definition.Name}";
        object result;
        if (discover)
        {
            result = new { capabilities = available.Select(q => new
            {
                definition = q.Definition with { Name = Name(q) }, institution = id, kind = "query",
                input = "none", output = q.Output, requires = q.Permission, available = true
            }) };
        }
        else
        {
            var query = available.SingleOrDefault(q => Name(q) == request.Capability) ?? throw Denied();
            result = await query.ReadAsync(services, new(actor.Principal.Id, actor.Participant.Id,
                issuer.Value, subject.Value, actor.Authentication.Client, correlation), ct);
        }
        return new Reply { Correlation = request.Correlation, ResultJson = JsonSerializer.Serialize(result, JsonSerializerOptions.Web) };
    }
}
