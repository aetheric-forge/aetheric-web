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

public sealed class ModuleQueryTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    const string Issuer = "https://issuer.example/realms/test";
    const string Institution = "world-forge";
    const string Read = "campus:world:read";
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(PrincipalKind.Agentic)]
    [InlineData(PrincipalKind.Human)]
    public async Task DiscoveryAndQueryEnforceTheSameActorAndPermission(PrincipalKind kind)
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
        var log = new ComparisonLog();
        builder.Logging.AddProvider(log);
        builder.Configuration["WorldForge:CompareGrants"] = "true";
        var reader = false;
        builder.Services.AddKeyedSingleton<Func<Guid, string, string?, CancellationToken, Task<bool>>>(
            "WorldForge.Allows", (id, action, world, _) =>
                Task.FromResult(reader && id == participant && action == "Read" && world == null));
        builder.Configuration["Campus:CompareMemberRole"] = "true";
        builder.Configuration["Campus:RequireMemberRole"] = "true";
        builder.Services.AddForgeAuthorization(builder.Environment, builder.Configuration);
        builder.Services.AddModuleQueries(builder.Configuration);
        var enabled = new HashSet<string> { Institution };
        builder.Services.AddSingleton(new ShellNavigation(true, enabled));
        QueryActor? seen = null;
        builder.Services.AddKeyedSingleton(Institution, new ModuleQueries(new Dictionary<string, InstitutionQuery>
        {
            ["worlds"] = new(new("worlds", "Catalogue"), "WorldSummary[]", Read, (_, actor, _) =>
            {
                seen = actor;
                return Task.FromResult<object>(new[] { new { name = "Istren" } });
            })
        }));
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
        Metadata Token(string role = Read, string audience = "campus-institutions", string member = "campus-member", string? group = null)
        {
            var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = audience, Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = "subject", ["azp"] = "fixture",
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
        var admin = await client.DiscoverAsync(request, Token(group: "/forge-admins"));
        Assert.Empty(JsonDocument.Parse(admin.ResultJson).RootElement.GetProperty("capabilities").EnumerateArray());
        var token = Token("world-player");
        var legacy = Token();
        Assert.DoesNotContain("world-forge.worlds", (await client.DiscoverAsync(request, legacy)).ResultJson);
        request.Capability = "world-forge.worlds";
        await Denied(client.QueryAsync(request, legacy));
        request.Capability = "";
        reader = true;
        var discovery = await client.DiscoverAsync(request, token);
        Assert.Contains("world-forge.worlds", discovery.ResultJson);
        Assert.Contains("WorldForge.Read", discovery.ResultJson);
        Assert.Null(seen);
        request.Capability = "world-forge.worlds";
        await Denied(client.ExecuteAsync(request, token));
        var reply = await client.QueryAsync(request, token);
        Assert.Contains(log.Messages, m => m.Contains("query Read grant comparison LegacyAllowed=False GrantAllowed=True"));
        Assert.Contains(log.Messages, m => m.Contains("discovery Read grant comparison LegacyAllowed=False GrantAllowed=True"));
        Assert.Contains("Istren", reply.ResultJson);
        Assert.Equal(request.Correlation, reply.Correlation);
        Assert.Equal(principal, seen!.PrincipalId);
        Assert.Equal(participant, seen.ParticipantId);
        Assert.Equal(Guid.Parse(request.Correlation), seen.Correlation);
        request.Capability = "game-room.worlds";
        await Denied(client.QueryAsync(request, token));
        request.Capability = "world-forge.worlds";
        reader = false;
        await Denied(client.QueryAsync(request, token));
        reader = true;
        enabled.Clear();
        await Denied(client.QueryAsync(request, token));
        enabled.Add(Institution);
        await Administration.ApplyAsync(root.FullName, revision, [new ChangeParticipant(participant, Suspended)], default);
        await Denied(client.QueryAsync(request, token));
    }
}
