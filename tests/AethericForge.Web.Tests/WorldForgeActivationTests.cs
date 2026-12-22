using System.Text.Json;
using AethericForge.Web.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AethericForge.Web.Tests;

public class WorldForgeActivationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Managed_slot_ignores_environment_when_disabled_or_delivery_missing(bool enabled)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var config = new ConfigurationManager { ["WorldForge:Enabled"] = "true" };
            config["Registry:Keycloak:ClientId"] = "test";
            config["Registry:Keycloak:ClientSecret"] = "fixture";
            config["Keycloak:Authority"] = "https://localhost";
            config["Keycloak:Realm"] = "test";
            config["PublicSite:ProtectionKeyDirectory"] = root.FullName;
            var activation = new WorldForgeActivation(root.FullName, root.FullName, root.FullName, "test");
            File.WriteAllText(Path.Combine(root.FullName, "world-forge.json"), JsonSerializer.Serialize(
                new WorldForgeActivation.Intent(Guid.NewGuid(), enabled, Guid.NewGuid(), new string('a', 40), DateTimeOffset.UtcNow)));
            await activation.ApplyAsync(config);
            Assert.Equal("false", config["WorldForge:Enabled"]);
            Assert.Equal(enabled ? 2 : 1, activation.Watched.Count);
        }
        finally { root.Delete(true); }
    }
}
