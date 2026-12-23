using System.Collections.Immutable;
using System.Text.Json;
using Aetheric.Provisioning.Engine;
using AethericForge.Web.Hosting;
using AethericForge.Web.Hosting.Modules;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace AethericForge.Web.Tests;

public class ManagedDiscoveryTests
{
    private sealed class DisposableMongoFactAttribute : FactAttribute
    {
        public DisposableMongoFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Marketing reader tests")
                Skip = "Requires the Web workflow's disposable MongoDB service on loopback.";
        }
    }

    [DisposableMongoFact]
    public async Task Matching_delivery_activates_only_the_approved_office()
    {
        const string id = "external-relations";
        const string user = "external-relations-discovery";
        const string database = "external_relations";
        var password = Guid.NewGuid().ToString("N");
        var module = await GitInstitutionWebModule.LoadBundledAsync(
            Path.Combine(AppContext.BaseDirectory, "modules", id, "module.json"), id);
        var directory = Directory.CreateTempSubdirectory();
        using var server = new MongoClient("mongodb://127.0.0.1:27217");
        try
        {
            await server.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "createUser", user }, { "pwd", password },
                { "roles", new BsonArray { new BsonDocument { { "role", "readWrite" }, { "db", database } } } }
            });

            var owner = new string('a', 64);
            var request = Guid.NewGuid();
            var intent = new ModuleActivation.Intent(Guid.NewGuid(), true, request, module.Source.Revision, DateTimeOffset.UtcNow);
            var settings = new Dictionary<string,string>
            {
                ["ExternalRelations:Enabled"] = "true",
                ["ExternalRelations:OwnerDeploymentId"] = owner,
                ["ExternalRelations:MongoDb:Host"] = "127.0.0.1",
                ["ExternalRelations:MongoDb:Port"] = "27217",
                ["ExternalRelations:MongoDb:Username"] = user,
                ["ExternalRelations:MongoDb:Password"] = password,
                ["ExternalRelations:MongoDb:DatabaseName"] = database,
                ["ExternalRelations:MongoDb:AuthenticationDatabase"] = "admin"
            };
            var deployment = InstitutionDeploymentAttempt.Identity(module.Source.Repository, id, "production");
            var artifact = new ConsumerConfiguration(1, id, deployment, id, module.Definition.Requirements.Version,
                "production", new string('b', 64), settings.ToImmutableDictionary()) { ProvisioningRequestId = request };
            File.WriteAllBytes(Path.Combine(directory.FullName, "configuration.json"), JsonSerializer.SerializeToUtf8Bytes(artifact));

            async Task<bool> Start(ModuleActivation.Intent desired, string expectedOwner)
            {
                File.WriteAllBytes(Path.Combine(directory.FullName, id + ".json"), JsonSerializer.SerializeToUtf8Bytes(desired));
                using var config = new ConfigurationManager
                {
                    ["PublicSite:Enabled"] = "false",
                    ["Activation:DesiredDirectory"] = directory.FullName,
                    ["Activation:ObservedDirectory"] = directory.FullName,
                    ["Activation:ExternalRelationsDirectory"] = directory.FullName,
                    ["Provisioning:Consumers:Environment"] = "production",
                    ["ExternalRelations:ExpectedOwnerDeploymentId"] = expectedOwner,
                    ["Registry:Keycloak:ClientId"] = "test",
                    ["Registry:Keycloak:ClientSecret"] = "fixture",
                    ["Keycloak:Authority"] = "https://localhost",
                    ["Keycloak:Realm"] = "test"
                };
                var slots = ModuleActivation.Create(config);
                foreach (var slot in slots.Values) await slot.ApplyAsync(config);
                Assert.False(config.GetValue<bool>("WorldForge:Enabled"));
                if (!config.GetValue<bool>("ExternalRelations:Enabled")) return false;
                Assert.Equal(deployment, config["ExternalRelations:DeploymentId"]);
                Assert.Equal(module.Source.Revision, slots[id].Revision);
                Assert.Equal(module.Definition.Requirements.Version, slots[id].InstitutionVersion);
                return true;
            }

            Assert.True(await Start(intent, owner));
            Assert.False(await Start(intent with { Request = Guid.NewGuid() }, owner));
            Assert.False(await Start(intent, new string('c', 64)));
            Assert.False(await Start(intent with { Enabled = false }, owner));
        }
        finally { directory.Delete(true); }
    }
}
