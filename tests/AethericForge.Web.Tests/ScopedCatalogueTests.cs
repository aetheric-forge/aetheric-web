using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting.Modules;
using Grpc.Core;
using Grpc.Net.Client;
using Institutional.Transport.V1;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace AethericForge.Web.Tests;

public sealed partial class ModuleQueryTests
{
    sealed class MongoTheory : TheoryAttribute
    {
        public MongoTheory()
        {
            if (Environment.GetEnvironmentVariable("WORLD_GRANTS_TEST_MONGO") != "1")
                Skip = "Requires a disposable MongoDB on loopback port 37029 and the World Forge bundle.";
        }
    }

    [MongoTheory]
    [InlineData(PrincipalKind.Human)]
    [InlineData(PrincipalKind.Agentic)]
    public async Task BundledCatalogueFiltersBeforeReturningAndRechecksAtInvocation(PrincipalKind kind)
    {
        var (builder, principal, participant, _, _) = await Setup(kind);
        var name = "test_worlds_" + Guid.NewGuid().ToString("N");
        using var client = new MongoClient("mongodb://127.0.0.1:37029/?directConnection=true&serverSelectionTimeoutMS=5000");
        var db = client.GetDatabase(name);
        try
        {
            var password = Guid.NewGuid().ToString("N");
            await db.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                ["createUser"] = "reader", ["pwd"] = password, ["roles"] = new BsonArray { "read" }
            });
            var mongo = builder.Configuration.GetSection("WorldForge:MongoDb");
            mongo["Host"] = "127.0.0.1";
            mongo["Port"] = "37029";
            mongo["DatabaseName"] = name;
            mongo["Username"] = "reader";
            mongo["Password"] = password;
            var module = await GitInstitutionWebModule.LoadBundledAsync(
                Path.Combine(AppContext.BaseDirectory, "modules", Institution, "module.json"), Institution);
            builder.Services.AddSingleton(TimeProvider.System);
            module.ConfigureServices(builder.Services, builder.Configuration, _ => null);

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
            var api = new InstitutionalWorkflow.InstitutionalWorkflowClient(channel);
            var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = "campus-institutions", Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = "subject", ["realm_access"] = new Dictionary<string, object> { ["roles"] = new[] { "campus:identity:read", "campus-member" } }
                }
            });
            var token = new Metadata { { "authorization", "Bearer " + jwt } };
            var request = new Request { Institution = Institution, Correlation = Guid.NewGuid().ToString() };
            var worlds = db.GetCollection<BsonDocument>("worlds");
            var grants = db.GetCollection<BsonDocument>("worldGrants");
            var visible = Guid.NewGuid().ToString("N");
            var hidden = Guid.NewGuid().ToString("N");
            foreach (var id in new[] { visible, hidden })
                await worlds.InsertOneAsync(new BsonDocument
                {
                    ["_id"] = id, ["Name"] = id == visible ? "Visible" : "Hidden", ["Phase"] = 0,
                    ["Premise"] = "Private", ["FounderSubject"] = "secret", ["FounderScheme"] = "fixture",
                    ["FoundedAtUtc"] = DateTime.UtcNow
                });
            var subjects = db.GetCollection<BsonDocument>("subjects");
            foreach (var id in new[] { visible, hidden })
                await subjects.InsertOneAsync(new BsonDocument
                {
                    ["_id"] = id, ["WorldId"] = id, ["Name"] = id == visible ? "Mill" : "Hidden",
                    ["Summary"] = "River", ["Details"] = "Stone", ["Classes"] = new BsonArray(),
                    ["Revision"] = 2, ["Request"] = "private"
                });
            Task Grant(Guid member, string world) => grants.InsertOneAsync(new BsonDocument
            {
                ["_id"] = Guid.NewGuid().ToString("N"), ["Participant"] = member.ToString("N"),
                ["Role"] = "Reader", ["Scope"] = world, ["EffectiveAt"] = DateTime.UtcNow.Ticks
            });
            using var scope = app.Services.CreateScope();
            var browser = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
            var user = new ClaimsPrincipal(new ClaimsIdentity(
                [new("forge:issuer", Issuer), new("sub", "subject"), new("forge:identity-scheme", "OpenIdConnect"),
                 new("forge:person-id", Guid.NewGuid().ToString())], "Cookies"));
            await Grant(principal, hidden);
            Assert.False((await browser.AuthorizeAsync(user, "WorldForge.Browse")).Succeeded);
            Assert.DoesNotContain("world-forge.worlds", (await api.DiscoverAsync(request, token)).ResultJson);
            await Grant(participant, visible);
            Assert.True((await browser.AuthorizeAsync(user, "WorldForge.Browse")).Succeeded);
            Assert.False((await browser.AuthorizeAsync(user, Read)).Succeeded);
            Assert.True((await browser.AuthorizeAsync(user, visible, Read)).Succeeded);
            Assert.False((await browser.AuthorizeAsync(user, hidden, Read)).Succeeded);
            var discovery = (await api.DiscoverAsync(request, token)).ResultJson;
            Assert.Contains("world-forge.worlds", discovery);
            Assert.DoesNotContain(visible, discovery);
            request.Capability = "world-forge.worlds";
            var json = (await api.QueryAsync(request, token)).ResultJson;
            var item = Assert.Single(JsonSerializer.Deserialize<JsonElement>(json).EnumerateArray());
            Assert.Equal(visible, item.GetProperty("id").GetString());
            Assert.Equal(new[] { "id", "name", "phase" }, item.EnumerateObject().Select(p => p.Name));
            foreach (var operation in new[] { "world", "subjects", "subject", "classifications",
                         "relationships", "relationship-types", "questions", "decisions" })
            {
                request.Capability = "world-forge." + operation;
                Assert.Contains(request.Capability, discovery);
                string Input(string world) => operation is "subject" or "decisions"
                    ? JsonSerializer.Serialize(new { world, id = visible }) : JsonSerializer.Serialize(new { world });
                request.CommandJson = Input(hidden);
                var denied = await Assert.ThrowsAsync<RpcException>(() => api.QueryAsync(request, token).ResponseAsync);
                Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
                request.CommandJson = Input(visible);
                var reply = await api.QueryAsync(request, token);
                if (operation == "world")
                {
                    Assert.Contains("Private", reply.ResultJson);
                    Assert.DoesNotContain("secret", reply.ResultJson);
                }
                else if (operation == "subjects")
                {
                    var row = Assert.Single(JsonSerializer.Deserialize<JsonElement>(reply.ResultJson).EnumerateArray());
                    Assert.Equal("Mill", row.GetProperty("name").GetString());
                    Assert.False(row.TryGetProperty("details", out _));
                }
                else if (operation == "subject")
                {
                    Assert.Contains("Stone", reply.ResultJson);
                    Assert.DoesNotContain("private", reply.ResultJson);
                    request.CommandJson = JsonSerializer.Serialize(new { world = visible, id = hidden });
                    Assert.Equal("Unavailable", (await api.QueryAsync(request, token)).ApplicationCode);
                }
                else if (operation == "decisions") Assert.Equal("Unavailable", reply.ApplicationCode);
                else Assert.Equal("[]", reply.ResultJson);
            }
            await grants.DeleteManyAsync(new BsonDocument("Scope", visible));
            Assert.False((await browser.AuthorizeAsync(user, visible, Read)).Succeeded);
            var revoked = await Assert.ThrowsAsync<RpcException>(() => api.QueryAsync(request, token).ResponseAsync);
            Assert.Equal(StatusCode.PermissionDenied, revoked.StatusCode);
            request.Capability = "world-forge.worlds";
            request.CommandJson = "";
            var error = await Assert.ThrowsAsync<RpcException>(() => api.QueryAsync(request, token).ResponseAsync);
            Assert.Equal(StatusCode.PermissionDenied, error.StatusCode);
        }
        finally
        {
            await db.RunCommandAsync<BsonDocument>(new BsonDocument("dropAllUsersFromDatabase", 1));
            await client.DropDatabaseAsync(name);
        }
    }
}
