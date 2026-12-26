using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using AethericForge.Runtime.Institutions.Abstractions.Models;
using AethericForge.Runtime.Institutions.Abstractions.Primitives;

namespace AethericForge.Web.Hosting.Modules;

public sealed class ModuleQueries
{
    public sealed record Registration(CapabilityContract Contract, CapabilityHandler Invoke);
    public IReadOnlyDictionary<string, Registration> Operations { get; }

    public ModuleQueries(string institution, IEnumerable<CapabilityDefinition> template, IInstitutionQueries provider)
    {
        var operations = new Dictionary<string, Registration>(StringComparer.Ordinal);
        foreach (var query in provider.Queries)
            Add(query?.Contract, query?.ReadAsync, OperationKind.Query);
        foreach (var command in provider.Commands)
            Add(command?.Contract, command?.ExecuteAsync, OperationKind.Command);
        Operations = operations.ToFrozenDictionary(StringComparer.Ordinal);

        void Add(CapabilityContract? contract, CapabilityHandler? handler, OperationKind kind)
        {
            var name = contract?.Definition?.Name;
            InvalidDataException Invalid(string reason) => new($"Invalid capability {institution}.{name}: {reason}.");
            if (contract == null || handler == null) throw Invalid("missing contract or handler");
            if (contract.Institution != institution || !Slug(institution) || !Slug(name))
                throw Invalid("invalid owner or local identifier");
            if (!template.Contains(contract.Definition!) || string.IsNullOrWhiteSpace(contract.Definition!.Description))
                throw Invalid("declare the same name and description in the template");
            if (contract.Kind != kind) throw Invalid("handler kind mismatch");
            if (contract.AuthorizeAsync == null || string.IsNullOrWhiteSpace(contract.Permission)
                || string.IsNullOrWhiteSpace(contract.Scope) || string.IsNullOrWhiteSpace(contract.Constraints))
                throw Invalid("missing authorization policy, permission, scope or constraints");
            if (!FieldsValid(contract.Input)) throw Invalid("invalid input fields");
            if (contract.Output == null || !Identifier(contract.Output.Name)
                || !FieldsValid(contract.Output.Fields) || contract.Output.Fields.Count == 0)
                throw Invalid("invalid result contract");
            var snapshot = contract with {
                Input = Array.AsReadOnly(contract.Input.ToArray()),
                Output = contract.Output with { Fields = Array.AsReadOnly(contract.Output.Fields.ToArray()) }
            };
            if (!operations.TryAdd($"{institution}.{name}", new(snapshot, handler)))
                throw Invalid("duplicate identifier");
        }
    }

    static bool Slug(string? value) => Regex.IsMatch(value ?? "", @"\A[a-z0-9][a-z0-9-]*\z");
    static bool Identifier(string? value) => Regex.IsMatch(value ?? "", @"\A[A-Za-z_][A-Za-z0-9_]*\z");

    static bool FieldsValid(IReadOnlyList<ContractField>? fields) =>
        fields != null && fields.All(f => f != null && Identifier(f.Name) && Enum.IsDefined(f.Type))
        && fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == fields.Count;

    public static bool Matches(JsonElement value, IReadOnlyList<ContractField> fields)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            var field = fields.FirstOrDefault(f => f.Name == property.Name);
            if (field == null || !seen.Add(property.Name)) return false;
            var item = property.Value;
            var valid = field.Type switch
            {
                FieldType.String => item.ValueKind == JsonValueKind.String,
                FieldType.Integer => item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out _),
                FieldType.Number => item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var n) && double.IsFinite(n),
                FieldType.Boolean => item.ValueKind is JsonValueKind.True or JsonValueKind.False,
                FieldType.Strings => item.ValueKind == JsonValueKind.Array &&
                    item.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String),
                _ => false
            };
            if (!valid) return false;
        }
        return fields.All(f => !f.Required || seen.Contains(f.Name));
    }
}
