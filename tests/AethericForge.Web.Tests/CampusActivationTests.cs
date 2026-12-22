using System.Text.Json;
using System.Text.Json.Nodes;
using Decisions.Activation;
using Xunit;

namespace AethericForge.Web.Tests;

public class CampusActivationTests
{
    [Fact]
    public void DefaultsPreserveInternalDeployment()
    {
        var settings = ActivationSettings.From(_ => null);
        Assert.Equal("https://sso.aethericforge.ca/", settings.KeycloakBaseUri.AbsoluteUri);
        Assert.Equal("int.aethericforge.ca", settings.Realm);
        Assert.Equal("provisioner", settings.ProvisionerClientId);
        Assert.Equal("forge-campus", settings.WebClientId);
        Assert.Equal(new[] { "https://aethericforge.ca/", "https://www.aethericforge.ca/" },
            settings.CampusOrigins.Select(x => x.AbsoluteUri));
    }

    [Fact]
    public void DeploymentParametersOverrideDefaults()
    {
        var values = new Dictionary<string, string>
        {
            ["Activation__KeycloakBaseUrl"] = "https://identity.example.net/auth",
            ["Activation__Realm"] = "campus-test",
            ["Activation__ProvisionerClientId"] = "provisioner-test",
            ["Activation__WebClientId"] = "web-test",
            ["Activation__CampusOrigins"] = "https://campus.example.net; https://other.example.net:8443"
        };
        var settings = ActivationSettings.From(key => values.GetValueOrDefault(key));
        Assert.Equal("https://identity.example.net/auth/", settings.KeycloakBaseUri.AbsoluteUri);
        Assert.Equal("campus-test", settings.Realm);
        Assert.Equal("provisioner-test", settings.ProvisionerClientId);
        Assert.Equal("web-test", settings.WebClientId);
        Assert.Equal(new[] { "https://campus.example.net/", "https://other.example.net:8443/" },
            settings.CampusOrigins.Select(x => x.AbsoluteUri));
    }

    [Theory]
    [InlineData("http://example.net")]
    [InlineData("https://example.net/path")]
    [InlineData("https://example.net/#fragment")]
    [InlineData("https://user@example.net")]
    [InlineData("https://example.net;")]
    [InlineData("")]
    public void RejectInvalidCallbackOrigins(string origins) =>
        Assert.Throws<InvalidOperationException>(() =>
            ActivationSettings.From(key => key == "Activation__CampusOrigins" ? origins : null));

    [Fact]
    public void ReconcileCallbacksIsIdempotentAndPreservesUnrelatedSettings()
    {
        var client = JsonNode.Parse("""
            {"redirectUris":["https://old.example/signin-oidc"],
             "attributes":{"post.logout.redirect.uris":"https://old.example/logout","unrelated":"keep"}}
            """)!.AsObject();
        var origins = ActivationSettings.From(_ => null).CampusOrigins;
        CampusWebConfiguration.ReconcileCallbacks(client, origins);
        var expected = client.ToJsonString();
        CampusWebConfiguration.ReconcileCallbacks(client, origins);
        Assert.Equal(expected, client.ToJsonString());
        Assert.True(client["standardFlowEnabled"]!.GetValue<bool>());
        Assert.Equal(3, client["redirectUris"]!.AsArray().Count);
        Assert.Contains("https://old.example/signin-oidc", expected);
        Assert.Equal("https://old.example/logout##https://aethericforge.ca/signout-callback-oidc##https://www.aethericforge.ca/signout-callback-oidc",
            client["attributes"]!["post.logout.redirect.uris"]!.GetValue<string>());
        Assert.Equal("keep", client["attributes"]!["unrelated"]!.GetValue<string>());
    }

    [Fact]
    public void RepairsExistingGroupMapperWithoutDiscardingUnrelatedConfig()
    {
        var mappers = JsonSerializer.Deserialize<JsonElement[]>("""
            [{"id":"existing","name":"another-name","protocol":"openid-connect","protocolMapper":"oidc-group-membership-mapper",
              "config":{"claim.name":"groups","full.path":"false","unrelated":"keep"}},
             {"id":"other","name":"other","protocol":"openid-connect","protocolMapper":"oidc-group-membership-mapper",
              "config":{"claim.name":"other"}}]
            """)!;
        var existing = CampusWebConfiguration.FindGroupMapper(mappers);
        Assert.True(existing.HasValue);
        var updated = CampusWebConfiguration.ReconcileGroupMapper(existing);
        Assert.Equal("existing", updated["id"]!.GetValue<string>());
        Assert.Equal("another-name", updated["name"]!.GetValue<string>());
        Assert.Equal("keep", updated["config"]!["unrelated"]!.GetValue<string>());
        Assert.True(CampusWebConfiguration.HasRequiredGroupClaims(JsonSerializer.SerializeToElement(updated)));
    }

    [Fact]
    public void NewMapperHasAllRequiredClaims()
    {
        var updated = CampusWebConfiguration.ReconcileGroupMapper(null);
        Assert.Equal("campus-groups", updated["name"]!.GetValue<string>());
        Assert.True(CampusWebConfiguration.HasRequiredGroupClaims(JsonSerializer.SerializeToElement(updated)));
    }

    [Fact]
    public void RejectsConflictingOrAmbiguousGroupMappers()
    {
        var conflict = JsonSerializer.Deserialize<JsonElement[]>("""
            [{"id":"existing","name":"campus-groups","protocol":"openid-connect","protocolMapper":"other","config":{}}]
            """)!;
        Assert.Throws<InvalidOperationException>(() => CampusWebConfiguration.FindGroupMapper(conflict));
        var duplicates = JsonSerializer.Deserialize<JsonElement[]>("""
            [{"id":"one","name":"campus-groups","protocol":"openid-connect","protocolMapper":"oidc-group-membership-mapper","config":{}},
             {"id":"two","name":"other","protocol":"openid-connect","protocolMapper":"oidc-group-membership-mapper","config":{"claim.name":"groups"}}]
            """)!;
        Assert.Throws<InvalidOperationException>(() => CampusWebConfiguration.FindGroupMapper(duplicates));
    }
}
