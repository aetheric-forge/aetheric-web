using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aetheric.Provisioning.Engine;
using Aetheric.Provisioning.Persistence;
using Decisions.Activation;

// Runs beside the admin's encrypted credential store. Never prints credentials or tokens.
// Inspect is read-only; prepare creates only this office's groups and adds an existing user.
// Configure-web reconciles callbacks and the group claim on the existing Campus client.
if (args.Length != 2 || args[0] is not ("inspect" or "prepare" or "configure-web") || string.IsNullOrWhiteSpace(args[1]))
{
    Console.Error.WriteLine("Usage: Decisions.Activation inspect|prepare|configure-web <existing-sso-username-or-uuid>");
    return 2;
}
const string organization = "administration-decisions";
var deploymentId = InstitutionDeploymentAttempt.Identity("https://github.com/aetheric-forge/adr-campus", "decisions", "production");
var store = new ManagedRootCredentialStore(
    Environment.GetEnvironmentVariable("RootCredentials__Directory") ?? "/data/root-credentials",
    Environment.GetEnvironmentVariable("RootCredentials__KeyDirectory") ?? "/data/root-key");
try
{
    var settings = ActivationSettings.FromEnvironment();
    var realm = settings.Realm;
    var client = await store.TryReadAsync("provisioner-client", default)
        ?? throw new InvalidOperationException("Saved provisioner client credential is required.");
    var issuer = new Uri(settings.KeycloakBaseUri, $"realms/{Uri.EscapeDataString(realm)}").AbsoluteUri;
    if (client.Host.TrimEnd('/') != issuer || client.Username != settings.ProvisionerClientId)
        throw new InvalidOperationException("Saved provisioner credential does not match this deployment.");
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = settings.KeycloakBaseUri,
        Timeout = TimeSpan.FromSeconds(30)
    };
    using var tokenResponse = await http.PostAsync($"realms/{Uri.EscapeDataString(realm)}/protocol/openid-connect/token",
        new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = client.Username!,
            ["client_secret"] = client.Password
        }));
    RequireSuccess(tokenResponse);
    using var token = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("access_token").GetString());
    var prefix = $"admin/realms/{Uri.EscapeDataString(realm)}/";
    // Resolve and validate the selected user before any write, for all operations.
    var selectedUser = await ResolveUser(args[1]);
    var userId = selectedUser.GetProperty("id").GetString()!;
    var username = selectedUser.GetProperty("username").GetString()!;
    if (args[0] == "configure-web")
    {
        var clients = await ReadArray($"clients?clientId={Uri.EscapeDataString(settings.WebClientId)}&exact=true");
        if (clients.Length != 1 || clients[0].GetProperty("publicClient").GetBoolean()
            || clients[0].GetProperty("clientId").GetString() != settings.WebClientId)
            throw new InvalidOperationException("Expected exactly one existing confidential Campus client.");
        var clientPath = "clients/" + Uri.EscapeDataString(clients[0].GetProperty("id").GetString()!);
        using var currentResponse = await http.GetAsync(prefix + clientPath);
        RequireSuccess(currentResponse);
        var current = JsonNode.Parse(await currentResponse.Content.ReadAsStringAsync())!.AsObject();

        var mapperPath = clientPath + "/protocol-mappers/models";
        var mappers = await ReadArray(mapperPath);
        // Reject ambiguous or incompatible existing mappings before changing the client.
        var existingMapper = CampusWebConfiguration.FindGroupMapper(mappers);
        var mapper = CampusWebConfiguration.ReconcileGroupMapper(existingMapper);
        var webMemberships = await ReadMemberships(userId);

        CampusWebConfiguration.ReconcileCallbacks(current, settings.CampusOrigins);
        using var updated = await http.PutAsJsonAsync(prefix + clientPath, current);
        RequireSuccess(updated);
        using var mapperResponse = existingMapper is null
            ? await http.PostAsJsonAsync(prefix + mapperPath, mapper)
            : await http.PutAsJsonAsync(prefix + mapperPath + "/" +
                Uri.EscapeDataString(existingMapper.Value.GetProperty("id").GetString()!), mapper);
        RequireSuccess(mapperResponse);

        var verifiedMapper = CampusWebConfiguration.FindGroupMapper(await ReadArray(mapperPath));
        if (verifiedMapper is null || !CampusWebConfiguration.HasRequiredGroupClaims(verifiedMapper.Value))
            throw new InvalidOperationException("Campus group mapper verification failed.");
        Console.WriteLine(JsonSerializer.Serialize(new { Client = settings.WebClientId, HttpsCallbacksConfigured = true,
            UserGroups = webMemberships.Select(x => x.GetProperty("path").GetString()).ToArray() }));
        return 0;
    }
    // Validate both names before creating either group or changing any memberships.
    var names = new[] { organization + "-members", organization + "-maintainers" };
    var groups = new List<(string Name, string? Id)>();
    foreach (var name in names) groups.Add((name, await FindOwnedGroup(name)));
    var memberships = await ReadMemberships(userId);
    var memberIds = memberships.Select(x => x.GetProperty("id").GetString()).ToHashSet();
    var result = new Dictionary<string, string>();
    foreach (var (name, priorId) in groups)
    {
        var id = priorId;
        if (args[0] == "prepare")
        {
            if (id is null)
            {
                using var created = await http.PostAsJsonAsync(prefix + "groups", new
                {
                    name,
                    attributes = new Dictionary<string, string[]>
                    {
                        ["aetheric.deployment-id"] = [deploymentId],
                        ["aetheric.organization-id"] = [organization]
                    }
                });
                // Concurrent creation is safe only when the group has our ownership attributes.
                if (created.StatusCode != HttpStatusCode.Conflict) RequireSuccess(created);
                id = await FindOwnedGroup(name) ?? throw new InvalidOperationException("Created group could not be verified.");
            }
            if (!memberIds.Contains(id))
            {
                using var added = await http.PutAsync(prefix + $"users/{Uri.EscapeDataString(userId)}/groups/{Uri.EscapeDataString(id)}", null);
                RequireSuccess(added);
            }
        }
        result[name.EndsWith("-maintainers") ? "MaintainerGroupId" : "MemberGroupId"] = id ?? "not-created";
    }
    if (args[0] == "prepare")
    {
        var verified = await ReadMemberships(userId);
        var ids = verified.Select(x => x.GetProperty("id").GetString()).ToHashSet();
        if (result.Values.Any(id => !ids.Contains(id))) throw new InvalidOperationException("Membership verification failed.");
    }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        Mode = args[0], Realm = realm, OrganizationId = organization, DisplayName = "Administration Decisions",
        DeploymentId = deploymentId, InitialMaintainer = username, Groups = result,
        HostActivated = false
    }, new JsonSerializerOptions { WriteIndented = true }));
    return 0;

    async Task<JsonElement> ResolveUser(string identifier)
    {
        JsonElement[] users;
        if (Guid.TryParse(identifier, out _))
        {
            using var response = await http.GetAsync(prefix + "users/" + Uri.EscapeDataString(identifier));
            RequireSuccess(response);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            users = [document.RootElement.Clone()];
        }
        else
        {
            users = (await ReadArray($"users?username={Uri.EscapeDataString(identifier)}&exact=true"))
                .Where(x => x.GetProperty("username").GetString() == identifier).ToArray();
        }
        if (users.Length != 1 || !users[0].GetProperty("enabled").GetBoolean()
            || (Guid.TryParse(identifier, out var expectedId)
                && (!Guid.TryParse(users[0].GetProperty("id").GetString(), out var actualId) || actualId != expectedId)))
            throw new InvalidOperationException("Select exactly one existing, enabled SSO user by username or UUID.");
        return users[0];
    }
    async Task<JsonElement[]> ReadMemberships(string userId)
    {
        var memberships = await ReadArray($"users/{Uri.EscapeDataString(userId)}/groups?first=0&max=10000");
        if (memberships.Length >= 10000) throw new InvalidOperationException("Membership pagination limit reached.");
        return memberships;
    }
    async Task<JsonElement[]> ReadArray(string path)
    {
        using var response = await http.GetAsync(prefix + path);
        RequireSuccess(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
    }
    async Task<string?> FindOwnedGroup(string name)
    {
        var matches = (await ReadArray($"groups?search={Uri.EscapeDataString(name)}&exact=true&briefRepresentation=false&first=0&max=100"))
            .Where(x => x.GetProperty("name").GetString() == name).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1) throw new InvalidOperationException("Ambiguous Decisions group name.");
        var group = matches[0];
        var id = group.GetProperty("id").GetString()!;
        // Read the complete representation; group search can omit attributes on some servers.
        using var response = await http.GetAsync(prefix + "groups/" + Uri.EscapeDataString(id));
        RequireSuccess(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var full = document.RootElement;
        if (full.GetProperty("path").GetString() != "/" + name
            || !full.TryGetProperty("attributes", out var attributes)
            || !OwnedAttribute(attributes, "aetheric.deployment-id", deploymentId)
            || !OwnedAttribute(attributes, "aetheric.organization-id", organization))
            throw new InvalidOperationException("Existing group is not owned by this Decisions office; refusing adoption.");
        return id;
    }
}
catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException or IOException)
{
    // Do not emit server bodies, root objects, URLs containing tokens, or exception chains.
    Console.Error.WriteLine(error is HttpRequestException ? "Identity request failed; check connectivity and permissions."
        : error is JsonException ? "Identity response had an unexpected format."
        : error is IOException ? "Could not read the encrypted credential store." : error.Message);
    return 1;
}

static bool OwnedAttribute(JsonElement attributes, string key, string expected) =>
    attributes.TryGetProperty(key, out var values) && values.ValueKind == JsonValueKind.Array
    && values.GetArrayLength() == 1 && values[0].GetString() == expected;

static void RequireSuccess(HttpResponseMessage response)
{
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"Identity operation returned HTTP {(int)response.StatusCode}.");
}
