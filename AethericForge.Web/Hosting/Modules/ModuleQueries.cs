using System.Security.Claims;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Runtime.Institutions.Campus.Participation;
using Grpc.Core;
using Institutional.Transport.V1;
using Microsoft.IdentityModel.Tokens;

namespace AethericForge.Web.Hosting.Modules;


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

public sealed class ModuleQueryService(ShellNavigation shell, ICampusIdentity campus, IServiceProvider services)
    : InstitutionalWorkflow.InstitutionalWorkflowBase
{
    public override Task<Reply> Discover(Request request, ServerCallContext context) => Run(request, context, null);
    public override Task<Reply> Query(Request request, ServerCallContext context) => Run(request, context, OperationKind.Query);
    public override Task<Reply> Execute(Request request, ServerCallContext context) => Run(request, context, OperationKind.Command);

    static RpcException Error(StatusCode code) => new(new Status(code, code.ToString()));

    static object Describe(ContractField field) =>
        new { field.Name, type = field.Type.ToString().ToLowerInvariant(), field.Required };

    static async Task<T> Invoke<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw Error(StatusCode.Cancelled); }
        catch (Exception) { throw Error(StatusCode.Internal); }
    }

    async Task<Reply> Run(Request request, ServerCallContext context, OperationKind? kind)
    {
        var id = request.Institution;
        if (!Guid.TryParseExact(request.Correlation, "D", out var correlation) || correlation == Guid.Empty ||
            string.IsNullOrWhiteSpace(id) || (kind == null ? request.Capability.Length != 0 || request.CommandJson.Length != 0
                : string.IsNullOrWhiteSpace(request.Capability)))
            throw Error(StatusCode.InvalidArgument);
        if (!shell.FullCampus || !shell.HasModule(id) ||
            services.GetKeyedService<ModuleQueries>(id) is not { } module) throw Error(StatusCode.Unavailable);
        var user = context.GetHttpContext().User;
        if (user.Identities.ToArray() is not [{ IsAuthenticated: true } identity] ||
            identity.FindAll("sub").ToArray() is not [var subject] ||
            identity.FindAll("iss").ToArray() is not [var issuer]) throw Error(StatusCode.Unauthenticated);
        var ct = context.CancellationToken;
        var actor = await Invoke(() => campus.ResolveParticipantAsync(new(new(issuer.Value, subject.Value),
            user.FindFirstValue("azp"), user.FindFirstValue("sid"), request.Correlation), id, ct), ct)
            ?? throw Error(StatusCode.FailedPrecondition);
        var caller = new QueryActor(actor.Principal.Id, actor.Participant.Id, issuer.Value, subject.Value,
            actor.Authentication.Client, correlation);
        CapabilityRequest Bind(CapabilityContract c, JsonElement? input) =>
            new(caller, id, $"{id}.{c.Definition.Name}", c.Kind, c.Permission, input);
        var reply = new Reply { Correlation = request.Correlation };
        if (kind == null)
        {
            var capabilities = new List<object>();
            foreach (var registration in module.Operations.Values)
            {
                var c = registration.Contract;
                var discovery = Bind(c, null);
                if (!await Invoke(() => c.AuthorizeAsync(services, discovery, ct), ct)) continue;
                capabilities.Add(new {
                    definition = c.Definition with { Name = discovery.Capability }, institution = id,
                    kind = c.Kind.ToString().ToLowerInvariant(), input = c.Input.Count == 0 ? "none" : "object",
                    parameters = c.Input.Select(Describe), output = c.Output.Name + (c.Output.Many ? "[]" : ""),
                    fields = c.Output.Fields.Select(Describe), requires = c.Permission, c.Scope, c.Constraints,
                    available = true, authorizationAtInvocation = true
                });
            }
            reply.ResultJson = JsonSerializer.Serialize(new { capabilities }, JsonSerializerOptions.Web);
            return reply;
        }
        if (!module.Operations.TryGetValue(request.Capability, out var operation)) throw Error(StatusCode.NotFound);
        var contract = operation.Contract;
        if (contract.Kind != kind) throw Error(StatusCode.Unimplemented);
        JsonElement input;
        try
        {
            input = JsonSerializer.Deserialize<JsonElement>(request.CommandJson.Length == 0 && kind == OperationKind.Query
                ? "{}" : request.CommandJson);
        }
        catch (JsonException) { throw Error(StatusCode.InvalidArgument); }
        if (!ModuleQueries.Matches(input, contract.Input)) throw Error(StatusCode.OutOfRange);
        var invocation = Bind(contract, input);
        if (!await Invoke(() => contract.AuthorizeAsync(services, invocation, ct), ct))
            throw Error(StatusCode.PermissionDenied);
        var result = await Invoke(() => operation.Invoke(services, invocation, ct), ct);
        if (result is ApplicationFailure failure)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(failure.Code ?? "", @"\A[a-zA-Z][a-zA-Z0-9_.-]{0,63}\z"))
                throw Error(StatusCode.Internal);
            reply.ApplicationCode = failure.Code;
            reply.Conflict = failure.Conflict;
            return reply;
        }
        var output = await Invoke(() => Task.FromResult(JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web)), ct);
        bool Valid(JsonElement item) => ModuleQueries.Matches(item, contract.Output.Fields);
        if (contract.Output.Many ? output.ValueKind != JsonValueKind.Array || !output.EnumerateArray().All(Valid) : !Valid(output))
            throw Error(StatusCode.Internal);
        reply.ResultJson = output.GetRawText();
        return reply;
    }
}
