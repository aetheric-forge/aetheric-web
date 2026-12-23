using System.Text.Json;
using AethericForge.Web.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AethericForge.Web.Tests;

public class WorldForgeActivationTests
{
    [Theory]
    [InlineData("world-forge", "WorldForge", true)]
    [InlineData("world-forge", "WorldForge", false)]
    [InlineData("external-relations", "ExternalRelations", true)]
    [InlineData("external-relations", "ExternalRelations", false)]
    public async Task Managed_slot_ignores_environment_when_disabled_or_delivery_missing(string id, string section, bool enabled)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var config = new ConfigurationManager { [section + ":Enabled"] = "true" };
            config["PublicSite:Enabled"] = "false";
            config["Registry:Keycloak:ClientId"] = "test";
            config["Registry:Keycloak:ClientSecret"] = "fixture";
            config["Keycloak:Authority"] = "https://localhost";
            config["Keycloak:Realm"] = "test";
            config["PublicSite:ProtectionKeyDirectory"] = root.FullName;
            var activation = new ModuleActivation(root.FullName, root.FullName, root.FullName, "test", id);
            File.WriteAllText(Path.Combine(root.FullName, id + ".json"), JsonSerializer.Serialize(
                new ModuleActivation.Intent(Guid.NewGuid(), enabled, Guid.NewGuid(), new string('a', 40), DateTimeOffset.UtcNow)));
            await activation.ApplyAsync(config);
            Assert.Equal("false", config[section + ":Enabled"]);
            Assert.Equal(enabled ? 2 : 1, activation.Watched.Count);
        }
        finally { root.Delete(true); }
    }
}
