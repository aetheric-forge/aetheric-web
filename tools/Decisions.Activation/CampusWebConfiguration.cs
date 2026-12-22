using System.Text.Json;
using System.Text.Json.Nodes;

namespace Decisions.Activation;

public sealed record ActivationSettings(Uri KeycloakBaseUri, string Realm, string ProvisionerClientId,
    string WebClientId, IReadOnlyList<Uri> CampusOrigins)
{
    public static ActivationSettings FromEnvironment() => From(Environment.GetEnvironmentVariable);

    public static ActivationSettings From(Func<string, string?> get)
    {
        string Read(string key, string fallback) => get(key) is { } value
            ? !string.IsNullOrWhiteSpace(value) ? value.Trim() : throw new InvalidOperationException($"{key} cannot be empty.")
            : fallback;
        var originList = Read("Activation__CampusOrigins", "https://aethericforge.ca;https://www.aethericforge.ca");
        var origins = originList.Split(';', StringSplitOptions.TrimEntries)
            .Select(value => ParseHttps(value, "Activation__CampusOrigins", originOnly: true))
            .Distinct().ToArray();
        return new ActivationSettings(
            ParseHttps(Read("Activation__KeycloakBaseUrl", "https://sso.aethericforge.ca"), "Activation__KeycloakBaseUrl"),
            Read("Activation__Realm", "int.aethericforge.ca"),
            Read("Activation__ProvisionerClientId", "provisioner"),
            Read("Activation__WebClientId", "forge-campus"), origins);
    }

    private static Uri ParseHttps(string value, string key, bool originOnly = false)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || (originOnly && uri.AbsolutePath != "/"))
            throw new InvalidOperationException($"{key} must contain an HTTPS {(originOnly ? "origin" : "base URL")} without credentials, query or fragment.");
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }
}

public static class CampusWebConfiguration
{
    private const string MapperName = "campus-groups";
    private const string MapperKind = "oidc-group-membership-mapper";
    private static readonly IReadOnlyDictionary<string, string> RequiredClaims = new Dictionary<string, string>
    {
        ["claim.name"] = "groups", ["full.path"] = "true",
        ["id.token.claim"] = "true", ["access.token.claim"] = "true", ["userinfo.token.claim"] = "true"
    };

    public static void ReconcileCallbacks(JsonObject client, IEnumerable<Uri> origins)
    {
        var redirects = client["redirectUris"] as JsonArray ?? new JsonArray();
        var attributes = client["attributes"] as JsonObject ?? new JsonObject();
        var logout = (attributes["post.logout.redirect.uris"]?.GetValue<string>() ?? "")
            .Split("##", StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var origin in origins)
        {
            var callback = new Uri(origin, "signin-oidc").AbsoluteUri;
            if (!redirects.Any(x => x?.GetValue<string>() == callback)) redirects.Add(callback);
            var logoutCallback = new Uri(origin, "signout-callback-oidc").AbsoluteUri;
            if (!logout.Contains(logoutCallback)) logout.Add(logoutCallback);
        }
        client["redirectUris"] = redirects.DeepClone();
        client["standardFlowEnabled"] = true;
        attributes["post.logout.redirect.uris"] = string.Join("##", logout);
        client["attributes"] = attributes.DeepClone();
    }

    // A named Campus mapper may be repaired; an equivalent groups-claim mapper can
    // also be reused. Do not repurpose unrelated claims or choose among duplicates.
    public static JsonElement? FindGroupMapper(IEnumerable<JsonElement> mappers)
    {
        var matches = mappers.Where(mapper => Get(mapper, "name") == MapperName
            || (mapper.TryGetProperty("config", out var config) && Get(config, "claim.name") == "groups")).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || Get(matches[0], "protocolMapper") != MapperKind
            || Get(matches[0], "protocol") != "openid-connect" || string.IsNullOrEmpty(Get(matches[0], "id")))
            throw new InvalidOperationException("Ambiguous or incompatible Campus groups mapper; refusing to replace it.");
        return matches[0];
    }

    public static JsonObject ReconcileGroupMapper(JsonElement? existing)
    {
        var mapper = existing is { } value ? JsonNode.Parse(value.GetRawText())!.AsObject()
            : new JsonObject { ["name"] = MapperName, ["protocol"] = "openid-connect", ["protocolMapper"] = MapperKind };
        var config = mapper["config"] as JsonObject ?? new JsonObject();
        foreach (var (key, expected) in RequiredClaims) config[key] = expected;
        mapper["config"] = config.DeepClone();
        return mapper;
    }

    public static bool HasRequiredGroupClaims(JsonElement mapper) =>
        mapper.TryGetProperty("config", out var config) && RequiredClaims.All(x => Get(config, x.Key) == x.Value);

    private static string? Get(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
