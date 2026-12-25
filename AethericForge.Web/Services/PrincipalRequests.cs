using System.Security.Cryptography;
using System.Text.Json;
using Aetheric.Provisioning.Persistence;
using AethericForge.Runtime.Abstractions.Interfaces.Identity.Lifecycle;
using AethericForge.Runtime.Institutions.Campus.Participation;

namespace AethericForge.Web.Services;

public record HumanCandidate(Guid Id, Participant[] Memberships, string[] SponsoredAgents);
public record PendingPrincipal(string Reference, string Digest, ExternalIdentity? Identity, Admit? Admission);
public record PrincipalInbox(int Revision, HumanCandidate[] Candidates, List<PendingPrincipal> Requests, int Invalid,
    AgentCandidate[] Agents, Participant[] Participants);
public record AgentCandidate(Guid Id, Participant[] Memberships);
public record AgentAdmission(int Revision, Guid PrincipalId, string Institution, string DisplayName,
    Guid Sponsor, Guid? Operator);
public enum ReviewAction { CreateHuman, BindHuman, AdmitHuman, Decline }
public record PrincipalDecision(string Reference, string Digest, int Revision, ReviewAction Action, Guid? Target);

public sealed class PrincipalRequests(IConfiguration config)
{
    private readonly string journal = RequiredPath(config, "Campus:Journal");
    private readonly string directory = RequiredPath(config, "Campus:Requests");

    internal static string RequiredPath(IConfiguration config, string key) =>
        config[key] is { } path && Path.IsPathFullyQualified(path) ? path :
            throw new InvalidOperationException($"Missing {key} path.");

    private static HumanCandidate[] Candidates(Journal current, ParticipationRegister register)
    {
        var changes = current.Entries.Select(e => e.Change).ToArray();
        var bound = changes.OfType<BindIdentity>().Select(b => b.PrincipalId).ToHashSet();
        var agents = changes.OfType<Admit>().Select(a => register.FindParticipant(a.Id)!)
            .Where(p => p.Classification == PrincipalKind.Agentic).ToArray();
        return changes.OfType<RegisterPrincipal>()
            .Where(p => p.Kind == PrincipalKind.Human && !bound.Contains(p.Id)
                && register.FindPrincipal(p.Id)?.State == IdentityState.Active)
            .Select(p =>
            {
                var members = register.ForPrincipal(p.Id).ToArray();
                return new HumanCandidate(p.Id, members, agents.Where(a => members.Any(m => m.Id == a.Sponsor))
                    .Select(a => a.DisplayName).ToArray());
            }).ToArray();
    }

    private static async Task<(PendingPrincipal Item, Change[] Batch)> ReadAsync(
        string path, ParticipationRegister register, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        var changes = JsonSerializer.Deserialize<Change[]>(bytes, Journal.Format);
        var files = new FileStorage(Path.GetDirectoryName(path)!);
        var key = changes switch
        {
            [RegisterPrincipal { Kind: PrincipalKind.Human } p, BindIdentity b]
                when p.Id != Guid.Empty && p.Id == b.PrincipalId && register.FindPrincipal(p.Id) == null
                && !string.IsNullOrWhiteSpace(b.Identity.Issuer) && !string.IsNullOrWhiteSpace(b.Identity.Subject)
                && register.Resolve(b.Identity) == null => JsonSerializer.Serialize(b.Identity),
            [Admit { Institution: HumanOnboarding.Office or HumanOnboarding.Forge, Sponsor: null, Operator: null, Description: "" } a]
                when a.Id != Guid.Empty && !string.IsNullOrWhiteSpace(a.DisplayName)
                && register.FindParticipant(a.Id) == null && register.FindParticipation(a.PrincipalId, a.Institution) == null
                && register.FindPrincipal(a.PrincipalId) is { Kind: PrincipalKind.Human, State: IdentityState.Active }
                    => $"{a.PrincipalId:D}/{a.Institution}",
            _ => throw new InvalidDataException("Invalid or stale proposal.")
        };
        if (files.PathFor(key, ".json") != path) throw new InvalidDataException("Request reference mismatch.");
        return (new(Path.GetFileNameWithoutExtension(path), Convert.ToHexString(SHA256.HashData(bytes)),
            (changes.Last() as BindIdentity)?.Identity, changes.First() as Admit), changes);
    }

    public async Task<PrincipalInbox> ListAsync(CancellationToken ct)
    {
        var current = await Journal.ReadAsync(journal, ct);
        var register = ParticipationRegister.Replay(current.Entries);
        List<PendingPrincipal> items = [];
        var invalid = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try { items.Add((await ReadAsync(path, register, ct)).Item); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or FileNotFoundException) { invalid++; }
        }
        var agents = current.Entries.Select(e => e.Change).OfType<RegisterPrincipal>()
            .Where(p => p.Kind == PrincipalKind.Agentic && register.FindPrincipal(p.Id)?.State == IdentityState.Active)
            .Select(p => new AgentCandidate(p.Id, register.ForPrincipal(p.Id).ToArray())).ToArray();
        var participants = current.Entries.Select(e => e.Change).OfType<Admit>()
            .Select(a => register.FindParticipant(a.Id)!)
            .Where(p => p.State == IdentityState.Active && register.FindPrincipal(p.PrincipalId)?.State == IdentityState.Active)
            .ToArray();
        return new(current.Entries.Length, Candidates(current, register), items, invalid, agents, participants);
    }

    public async Task<string> AdmissionInstitutionAsync(PrincipalDecision decision, CancellationToken ct)
    {
        var path = RequestPath(decision);
        var current = await Journal.ReadAsync(journal, ct);
        if (decision.Revision != current.Entries.Length) throw new InvalidOperationException("Revision changed.");
        var (item, _) = await ReadAsync(path + ".json", ParticipationRegister.Replay(current.Entries), ct);
        if (item.Digest != decision.Digest) throw new InvalidOperationException("Proposal changed.");
        return item.Admission?.Institution ?? throw new InvalidDataException("Expected an admission.");
    }

    private string RequestPath(PrincipalDecision decision)
    {
        if (decision.Reference is not { Length: 64 } || !decision.Reference.All(char.IsAsciiHexDigitUpper))
            throw new InvalidDataException();
        return Path.Combine(directory, decision.Reference);
    }

    public async Task<Guid> AdmitAgentAsync(AgentAdmission admission, ExternalIdentity reviewer, CancellationToken ct)
    {
        if (admission.Institution is not (HumanOnboarding.Forge or HumanOnboarding.Office)
            || string.IsNullOrWhiteSpace(admission.DisplayName) || admission.DisplayName.Length > 120
            || string.IsNullOrWhiteSpace(reviewer.Issuer) || string.IsNullOrWhiteSpace(reviewer.Subject))
            throw new InvalidDataException();
        var storage = new FileStorage(Path.GetDirectoryName(journal)!);
        await using var journalLock = await FileStorage.LockAsync(storage.PathFor("participation", ".lock"), ct);
        var current = await Journal.ReadAsync(journal, ct);
        if (admission.Revision != current.Entries.Length) throw new InvalidOperationException("Revision changed.");
        var register = ParticipationRegister.Replay(current.Entries);
        if (register.FindPrincipal(admission.PrincipalId)?.Kind != PrincipalKind.Agentic ||
            register.FindParticipant(admission.Sponsor)?.Classification != PrincipalKind.Human)
            throw new InvalidDataException("Expected an agent and a human sponsor.");

        // Replay below also checks lifecycle, duplicate affiliations and both relationships under the lock.
        var id = Guid.NewGuid();
        await AppendAsync(current, [new Admit(id, admission.PrincipalId, admission.Institution,
            admission.DisplayName.Trim(), "", admission.Sponsor, admission.Operator)], reviewer, DateTimeOffset.UtcNow, ct);
        return id;
    }

    // Only invoked by the isolated reviewer. Use the same lock and replay rules as Campus Admin.
    public async Task DecideAsync(PrincipalDecision decision, ExternalIdentity reviewer, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reviewer.Issuer) || string.IsNullOrWhiteSpace(reviewer.Subject))
            throw new InvalidDataException();
        var storage = new FileStorage(Path.GetDirectoryName(journal)!);
        var path = RequestPath(decision);
        await using var requestLock = await FileStorage.LockAsync(path + ".lock", ct);
        await using var journalLock = await FileStorage.LockAsync(storage.PathFor("participation", ".lock"), ct);
        var current = await Journal.ReadAsync(journal, ct);
        if (decision.Revision != current.Entries.Length) throw new InvalidOperationException("Revision changed.");
        var register = ParticipationRegister.Replay(current.Entries);
        var (item, batch) = await ReadAsync(path + ".json", register, ct);
        if (decision.Digest != item.Digest) throw new InvalidOperationException("Proposal changed.");

        var at = DateTimeOffset.UtcNow;
        if (decision.Action == ReviewAction.Decline)
        {
            var receipt = JsonSerializer.SerializeToUtf8Bytes(new { reviewer, at, decision });
            await FileStorage.WriteAsync(path + ".json.declined", receipt, ct);
            File.Delete(path + ".json");
            return;
        }

        Change[] approved = decision.Action switch
        {
            ReviewAction.BindHuman when item.Identity != null && decision.Target is Guid id
                && Candidates(current, register).Any(c => c.Id == id) => [new BindIdentity(id, item.Identity)],
            ReviewAction.CreateHuman when item.Identity != null && decision.Target == null => batch,
            ReviewAction.AdmitHuman when item.Admission != null && decision.Target == null => batch,
            _ => throw new InvalidDataException("Decision does not match proposal.")
        };
        await AppendAsync(current, approved, reviewer, at, ct);
        File.Delete(path + ".json");
    }

    private async Task AppendAsync(Journal current, Change[] approved, ExternalIdentity reviewer,
        DateTimeOffset at, CancellationToken ct)
    {
        var actor = JsonSerializer.Serialize(reviewer);
        var next = new Journal(1, [.. current.Entries, .. approved.Select(c => new Entry(actor, at, c))]);
        ParticipationRegister.Replay(next.Entries);
        // Stage privately, then preserve group read access for MCP before the atomic rename.
        var stage = journal + "." + Guid.NewGuid().ToString("N") + ".stage";
        try
        {
            await FileStorage.WriteAsync(stage, JsonSerializer.SerializeToUtf8Bytes(next, Journal.Format), ct);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(stage, File.GetUnixFileMode(journal) &
                    (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead));
            File.Move(stage, journal, true);
        }
        finally { File.Delete(stage); }
    }
}
