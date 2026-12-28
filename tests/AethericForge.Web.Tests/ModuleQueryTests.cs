extern alias gateway;
using System.Net.Http.Json;
using Tools = gateway::CampusTools;
using Workflow = gateway::WorkflowClient;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text.Json;
using Aetheric.Campus.Admin;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;
using AethericForge.Web.Hosting.Modules;
using Grpc.Core;
using Grpc.Net.Client;
using Institutional.Transport.V1;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using static AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle.IdentityState;

namespace AethericForge.Web.Tests;

public sealed partial class ModuleQueryTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    const string Issuer = "https://issuer.example/realms/test";
    const string Institution = "world-forge";
    const string Read = "WorldForge.Read";
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(PrincipalKind.Agentic)]
    [InlineData(PrincipalKind.Human)]
    public async Task DiscoveryAndQueryEnforceTheSameActorAndPermission(PrincipalKind kind)
    {
        var (builder, principal, participant, revision, enabled) = await Setup(kind);
        var reader = false;
        QueryActor? seen = null;
        var calls = 0;
        var grants = new HashSet<(Guid, string, string)>();
        bool Allows(CapabilityRequest r) => r.Actor.ParticipantId == participant && r.Institution == Institution &&
            (r.Permission == Read ? reader : grants.Any(g => g.Item1 == r.Actor.ParticipantId &&
                g.Item2 == r.Permission && (r.Arguments == null || g.Item3 == r.Arguments.Value.GetProperty("target").GetString())));
        CapabilityContract Contract(string name, OperationKind kind, string permission, ContractField[] input, ResultContract output) =>
            new(Institution, new(name, "Fixture " + name), kind, input, output, permission,
                input.Length == 0 ? "Institution" : "target", "single request",
                (_, r, _) => Task.FromResult(Allows(r)));
        var catalogue = Contract("worlds", OperationKind.Query, Read, [], new("Summary", [new("name", FieldType.String)], true));
        var lookup = Contract("lookup", OperationKind.Query, "Fixture.Read",
            [new("target", FieldType.String), new("limit", FieldType.Integer, false)],
            new("Summary", [new("limit", FieldType.Integer)]));
        var save = Contract("save", OperationKind.Command, "Fixture.Write",
            [new("target", FieldType.String), new("operation", FieldType.String)],
            new("Receipt", [new("id", FieldType.String), new("revision", FieldType.Integer)]));
        Task<object> Handle(IServiceProvider _, CapabilityRequest request, CancellationToken ct)
        {
            seen = request.Actor;
            var input = request.Arguments!.Value;
            if (request.Permission == Read) return Task.FromResult<object>(new[] { new { name = "Istren" } });
            if (request.Kind == OperationKind.Query)
                return Task.FromResult<object>(new { limit = input.TryGetProperty("limit", out var n) ? n.GetInt32() : 1 });
            calls++;
            var id = input.GetProperty("operation").GetString();
            return Task.FromResult<object>(id switch {
                "stale" => new ApplicationFailure("revision_changed", true),
                "invalid" => new ApplicationFailure("invalid_title"),
                "fault" => throw new InvalidOperationException("private details"),
                "leak" => new { secret = "private details" },
                _ => new { id, revision = 2 }
            });
        }
        builder.Services.AddKeyedSingleton(Institution, new ModuleQueries(Institution,
            [catalogue.Definition, lookup.Definition, save.Definition],
            new FixtureOperations([new(catalogue, Handle), new(lookup, Handle)], [new(save, Handle)])));
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa);
        builder.Services.Configure<JwtBearerOptions>(ModuleQueryHosting.Scheme, o =>
            o.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { key } });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapModuleQueries();
        await app.StartAsync();
        using var channel = GrpcChannel.ForAddress("https://localhost",
            new GrpcChannelOptions { HttpHandler = app.GetTestServer().CreateHandler() });
        var client = new InstitutionalWorkflow.InstitutionalWorkflowClient(channel);
        Metadata Token(string role = Read, string audience = "campus-institutions", string member = "campus-member", string? group = null, string subject = "subject")
        {
            var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = subject, ["azp"] = "fixture",
                    ["groups"] = new[] { group ?? "/test" },
                    ["realm_access"] = new Dictionary<string, object> { ["roles"] = group == null
                        ? new[] { "campus:identity:read", role, member } : Array.Empty<string>() }
                }
            });
            return new Metadata { { "authorization", "Bearer " + jwt } };
        }
        var request = new Request { Institution = Institution, Correlation = Guid.NewGuid().ToString() };
        async Task Denied(AsyncUnaryCall<Reply> call, StatusCode code = StatusCode.PermissionDenied)
        {
            var error = await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync);
            Assert.Equal(code, error.StatusCode);
        }
        await Denied(client.DiscoverAsync(request, Token(audience: "other")), StatusCode.Unauthenticated);
        await Denied(client.DiscoverAsync(request, Token(member: "campus-members")));
        await Denied(client.DiscoverAsync(request, Token(group: "/unit/forge-admins")));
        await Denied(client.DiscoverAsync(request, Token(subject: "unknown")), StatusCode.FailedPrecondition);
        var outsider = Guid.NewGuid();
        revision = await Administration.ApplyAsync(root.FullName, revision, [
            new RegisterPrincipal(outsider, PrincipalKind.Human),
            new BindIdentity(outsider, new(Issuer, "outsider"))
        ], default);
        await Denied(client.DiscoverAsync(request, Token(subject: "outsider")), StatusCode.FailedPrecondition);
        revision = await Administration.ApplyAsync(root.FullName, revision, [
            new Admit(Guid.NewGuid(), outsider, "external-relations", "Member", "", null, null)
        ], default);
        await Denied(client.DiscoverAsync(request, Token(subject: "outsider")), StatusCode.FailedPrecondition);
        var admin = await client.DiscoverAsync(request, Token(group: "/forge-admins"));
        Assert.Empty(JsonDocument.Parse(admin.ResultJson).RootElement.GetProperty("capabilities").EnumerateArray());
        var token = Token("world-player");
        var noGrant = Token();
        Assert.DoesNotContain("world-forge.worlds", (await client.DiscoverAsync(request, noGrant)).ResultJson);
        request.Capability = "world-forge.worlds";
        await Denied(client.QueryAsync(request, noGrant));
        request.Capability = "";
        reader = true;
        var discovery = await client.DiscoverAsync(request, token);
        Assert.Contains("world-forge.worlds", discovery.ResultJson);
        Assert.Contains("WorldForge.Read", discovery.ResultJson);
        Assert.Null(seen);
        request.Capability = "world-forge.worlds";
        await Denied(client.ExecuteAsync(request, token), StatusCode.Unimplemented);
        var reply = await client.QueryAsync(request, token);
        Assert.Contains("Istren", reply.ResultJson);
        Assert.Equal(request.Correlation, reply.Correlation);
        Assert.Equal(principal, seen!.PrincipalId);
        Assert.Equal(participant, seen.ParticipantId);
        Assert.Equal(Guid.Parse(request.Correlation), seen.Correlation);
        request.Capability = "game-room.worlds";
        await Denied(client.QueryAsync(request, token), StatusCode.NotFound);
        request.Capability = "world-forge.worlds";
        reader = false;
        await Denied(client.QueryAsync(request, token));
        reader = true;
        grants.Add((participant, "Fixture.Read", "protected"));
        grants.Add((participant, "Fixture.Write", "protected"));
        grants.Add((Guid.NewGuid(), "Fixture.Write", "another"));
        using var workflow = new Workflow(Institution, channel, GrpcChannel.ForAddress("https://fallback.invalid"));
        var gatewayBuilder = WebApplication.CreateBuilder();
        gatewayBuilder.WebHost.UseTestServer();
        gatewayBuilder.Services.AddHttpContextAccessor();
        gatewayBuilder.Services.AddSingleton(workflow);
        gatewayBuilder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<Tools>();
        await using var gatewayApp = gatewayBuilder.Build();
        gatewayApp.MapMcp("/mcp");
        await gatewayApp.StartAsync();
        using var http = gatewayApp.GetTestClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        http.DefaultRequestHeaders.Add("Authorization", token.Single().Value);
        Task<JsonElement> Tool(string name, object arguments) => InvokeTool(http, name, arguments);
        var metadata = await Tool("campus_capabilities", new { institution = Institution });
        var descriptions = metadata.GetProperty("result").GetProperty("capabilities");
        Assert.Equal(3, descriptions.GetArrayLength());
        Assert.DoesNotContain("protected", descriptions.ToString());
        var command = descriptions.EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "command");
        Assert.Equal("world-forge.save", command.GetProperty("definition").GetProperty("name").GetString());
        Assert.Equal("target", command.GetProperty("scope").GetString());
        Assert.Equal(2, command.GetProperty("parameters").GetArrayLength());
        Assert.Equal("Receipt", command.GetProperty("output").GetString());
        async Task<JsonElement> Call(string name, object args, bool write = false)
        {
            var capability = Institution + "." + name;
            return write
                ? await Tool("campus_execute", new { institution = Institution, capability, command = args })
                : await Tool("campus_query", new { institution = Institution, capability, parameters = args });
        }
        Assert.Contains("Istren", (await Tool("campus_query", new { institution = Institution,
            capability = "world-forge.worlds" })).ToString());
        var read = await Call("lookup", new { target = "protected", limit = 12 });
        Assert.Equal(12, read.GetProperty("result").GetProperty("limit").GetInt32());
        Assert.Equal(read.GetProperty("correlation").GetGuid(), seen!.Correlation);
        Assert.Equal(Issuer, seen.Issuer);
        Assert.Equal("subject", seen.Subject);
        Assert.Equal(1, (await Call("lookup", new { target = "protected" })).GetProperty("result").GetProperty("limit").GetInt32());
        foreach (var invalid in new object[] { new { }, new { target = 3 }, new { target = "protected", limit = "1" },
            new { target = "protected", participantId = participant }, new { target = "protected", principalId = principal } })
            Assert.Equal("OutOfRange", (await Call("lookup", invalid)).GetProperty("error").GetString());
        Assert.Equal("PermissionDenied", (await Call("lookup", new { target = "another" })).GetProperty("error").GetString());
        var payload = new { target = "protected", operation = "retry-123" };
        Assert.Equal("NotFound", (await Call("missing", payload, true)).GetProperty("error").GetString());
        Assert.Equal("Unimplemented", (await Call("save", payload)).GetProperty("error").GetString());
        Assert.Equal("OutOfRange", (await Call("save", new { target = "protected" }, true)).GetProperty("error").GetString());
        Assert.Equal("PermissionDenied", (await Call("save", new { target = "another", operation = "x" }, true)).GetProperty("error").GetString());
        grants.Remove((participant, "Fixture.Write", "protected"));
        Assert.Equal("PermissionDenied", (await Call("save", payload, true)).GetProperty("error").GetString());
        Assert.Equal(0, calls);
        grants.Add((participant, "Fixture.Write", "protected"));
        var receipt = await Call("save", payload, true);
        Assert.Equal("retry-123", receipt.GetProperty("result").GetProperty("id").GetString());
        Assert.Equal(2, receipt.GetProperty("result").GetProperty("revision").GetInt32());
        Assert.Equal(receipt.GetProperty("correlation").GetGuid(), seen!.Correlation);
        Assert.Equal(1, calls);
        foreach (var (operation, error) in new[] { ("invalid", "ApplicationValidation"), ("stale", "ApplicationConflict"),
            ("fault", "Internal"), ("leak", "Internal") })
        {
            var failure = await Call("save", new { target = "protected", operation }, true);
            Assert.Equal(error, failure.GetProperty("error").GetString());
            Assert.DoesNotContain("private details", failure.ToString());
            if (operation == "stale") Assert.Equal("revision_changed", failure.GetProperty("code").GetString());
        }
        Assert.Equal(5, calls);
        request.CommandJson = """{"target":"protected","target":"another"}""";
        request.Capability = "world-forge.lookup";
        await Denied(client.QueryAsync(request, token), StatusCode.OutOfRange);
        request.Capability = "world-forge.worlds";
        request.CommandJson = "{";
        await Denied(client.QueryAsync(request, token), StatusCode.InvalidArgument);
        request.CommandJson = "{}";
        await Denied(client.QueryAsync(request), StatusCode.Unauthenticated);
        request.CommandJson = "";
        enabled.Clear();
        await Denied(client.QueryAsync(request, token), StatusCode.Unavailable);
        enabled.Add(Institution);
        revision = await Administration.ApplyAsync(root.FullName, revision, [new ChangePrincipal(principal, Suspended)], default);
        Assert.Equal("FailedPrecondition", (await Call("save", payload, true)).GetProperty("error").GetString());
        revision = await Administration.ApplyAsync(root.FullName, revision, [new ChangePrincipal(principal, Active),
            new ChangeParticipant(participant, Suspended)], default);
        Assert.Equal("FailedPrecondition", (await Call("save", payload, true)).GetProperty("error").GetString());
        Assert.Equal(5, calls);
        await Denied(client.QueryAsync(request, token), StatusCode.FailedPrecondition);
        await Administration.ApplyAsync(root.FullName, revision, [
            new ChangeParticipant(participant, Active),
            kind == PrincipalKind.Human ? new ChangePrincipal(principal, Retired) : new ChangeParticipant(participant, Retired)
        ], default);
        Assert.Equal("FailedPrecondition", (await Call("save", payload, true)).GetProperty("error").GetString());
        Assert.Equal(5, calls);
    }

    static async Task<JsonElement> InvokeTool(HttpClient http, string name, object arguments)
    {
        using var response = await http.PostAsJsonAsync("/mcp", new {
            jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments }
        });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            body = body.Split('\n').First(line => line.StartsWith("data:") && line.Contains("result"))[5..];
        var content = JsonSerializer.Deserialize<JsonElement>(body).GetProperty("result").GetProperty("content");
        return JsonSerializer.Deserialize<JsonElement>(content[0].GetProperty("text").GetString()!);
    }

    private async Task<(WebApplicationBuilder Builder, Guid Principal, Guid Participant, int Revision,
        HashSet<string> Enabled)> Setup(PrincipalKind kind)
    {
        var human = Guid.NewGuid();
        var sponsor = Guid.NewGuid();
        var principal = Guid.NewGuid();
        var participant = Guid.NewGuid();
        var revision = await Administration.ApplyAsync(root.FullName, 0, [
            new RegisterPrincipal(human, PrincipalKind.Human),
            new Admit(sponsor, human, Institution, "Sponsor", "", null, null),
            new RegisterPrincipal(principal, kind), new BindIdentity(principal, new(Issuer, "subject")),
            new Admit(participant, principal, Institution, "Member", "", kind == PrincipalKind.Agentic ? sponsor : null, null)
        ], default);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Registry:Keycloak:Authority"] = "https://issuer.example";
        builder.Configuration["Registry:Keycloak:Realm"] = "test";
        builder.Configuration["Registry:Keycloak:ClientId"] = "fixture";
        builder.Configuration["Registry:Keycloak:ClientSecret"] = "fixture";
        builder.Configuration["Campus:Journal"] = Path.Combine(root.FullName, "participation.json");
        builder.Configuration["Campus:CompareMemberRole"] = "true";
        builder.Configuration["Campus:RequireMemberRole"] = "true";
        builder.Services.AddForgeAuthorization(builder.Environment, builder.Configuration);
        builder.Services.AddModuleQueries(builder.Configuration);
        var enabled = new HashSet<string> { Institution };
        builder.Services.AddSingleton(new ShellNavigation(true, enabled));
        return (builder, principal, participant, revision, enabled);
    }
}
