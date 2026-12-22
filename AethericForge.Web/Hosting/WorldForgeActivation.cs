using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheric.Provisioning.Engine;
using Forge.Primitives.MongoDb;
using MongoDB.Driver;

namespace AethericForge.Web.Hosting;

// Intent, scoped delivery and host acknowledgements have separate writers and mounts.
public sealed class WorldForgeActivation(string desired, string observed, string consumer, string environment)
{
    public sealed record Intent(Guid Change, bool Enabled, Guid Request, string Revision, DateTimeOffset Changed);
    public const string Repository = "https://github.com/aetheric-forge/world-forge";
    private readonly Dictionary<string, string?> watched = [];
    private Intent? intent;
    private bool failed;
    public string? Revision => intent?.Revision;
    public IReadOnlyDictionary<string, string?> Watched => watched;
    private static readonly JsonSerializerOptions Strict = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static WorldForgeActivation? Create(IConfiguration config) =>
        config["Activation:DesiredDirectory"] is { } directory
            ? new(directory, config["Activation:ObservedDirectory"] ?? throw new InvalidOperationException("Observation directory required."),
                config["Activation:WorldForgeDirectory"] ?? throw new InvalidOperationException("Consumer directory required."),
                config["Provisioning:Consumers:Environment"] ?? throw new InvalidOperationException("Consumer environment required."))
            : null;

    private byte[]? Watch(string path)
    {
        watched[path] = null;
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        watched[path] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (bytes.Length > 65536) throw new InvalidDataException();
        return bytes;
    }

    public async Task ApplyAsync(ConfigurationManager configuration)
    {
        configuration["WorldForge:Enabled"] = "false";
        try
        {
            var bytes = Watch(Path.Combine(desired, "world-forge.json"));
            if (bytes is null) return;
            intent = JsonSerializer.Deserialize<Intent>(bytes, Strict) ?? throw new InvalidDataException();
            if (!intent.Enabled) return;
            // A previously anonymous host must remain usable if sign-in is not ready.
            var identity = InstitutionServiceConfiguration.Resolve(configuration, "Registry", "Keycloak");
            if (string.IsNullOrWhiteSpace(identity["Keycloak:Realm"]) || string.IsNullOrWhiteSpace(identity["Keycloak:Authority"])
                || (configuration.GetValue("PublicSite:Enabled", true) && string.IsNullOrWhiteSpace(configuration["PublicSite:ProtectionKeyDirectory"])))
                throw new InvalidDataException();
            var artifact = Watch(Path.Combine(consumer, "configuration.json")) ?? throw new InvalidDataException();
            var manifest = JsonSerializer.Deserialize<ConsumerConfiguration>(artifact, Strict) ?? throw new InvalidDataException();
            if (intent.Change == Guid.Empty || intent.Request == Guid.Empty || manifest.ProvisioningRequestId != intent.Request
                || manifest.Module != "world-forge" || manifest.InstitutionId != manifest.Module || manifest.Version != 1
                || manifest.Environment != environment || manifest.DeploymentId != InstitutionDeploymentAttempt.Identity(Repository, manifest.Module, environment)
                || !System.Text.RegularExpressions.Regex.IsMatch(manifest.PlanId, @"\A[0-9a-f]{64}\z")
                || !WebModuleConsumerProfiles.RequiredSettings(manifest.Module).SetEquals(manifest.Settings.Keys)
                || manifest.Settings.Values.Any(string.IsNullOrWhiteSpace) || manifest.Settings["WorldForge:Enabled"] != "true")
                throw new InvalidDataException();
            var settings = manifest.Settings.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)).ToArray();
            var options = new ConfigurationBuilder().AddInMemoryCollection(settings).Build()
                .GetSection("WorldForge:MongoDb").Get<MongoOptions>()!;
            if (options.Host.Contains('@') || options.Host.Contains('/') || options.Port is < 1 or > 65535)
                throw new InvalidDataException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var client = new MongoClient(options.ToConnectionString());
            using var cursor = await client.GetDatabase(options.DatabaseName).ListCollectionNamesAsync(cancellationToken: timeout.Token);
            configuration.AddInMemoryCollection(settings);
        }
        catch (Exception) { Fail(configuration); }
    }

    public void Fail(ConfigurationManager configuration)
    {
        failed = true;
        configuration["WorldForge:Enabled"] = "false";
    }

    public async Task ReportAsync(IHostApplicationLifetime lifetime, bool loaded, ILogger logger)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            var path = Path.Combine(observed, "world-forge.json");
            try
            {
                var report = new { Change = intent?.Change ?? Guid.Empty,
                    State = loaded ? "Running" : failed ? "Failed" : "Stopped", Seen = DateTimeOffset.UtcNow };
                await File.WriteAllBytesAsync(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(report));
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { logger.LogWarning("Cannot persist World Forge host confirmation."); }
            if (!await timer.WaitForNextTickAsync(lifetime.ApplicationStopping)) break;
        }
    }
}
