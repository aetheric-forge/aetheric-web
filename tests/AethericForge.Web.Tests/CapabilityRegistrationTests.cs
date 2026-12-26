using AethericForge.Runtime.Institutions.Abstractions.Primitives;
using AethericForge.Web.Hosting.Modules;
using Xunit;

namespace AethericForge.Web.Tests;

internal sealed record FixtureOperations(IReadOnlyCollection<InstitutionQuery> Queries,
    IReadOnlyCollection<InstitutionCommand> Commands) : IInstitutionQueries;

public class CapabilityRegistrationTests
{
    [Fact]
    public void RegistrationRequiresConsistentContractsAndDistinctNames()
    {
        CapabilityContract contract = new("sample", new("lookup", "Read one item"), OperationKind.Query,
            [new("id", FieldType.String)], new("Item", [new("name", FieldType.String)]),
            "Sample.Read", "item", "one target", (_, _, _) => Task.FromResult(true));
        CapabilityHandler read = (_, _, _) => Task.FromResult<object>(new { name = "example" });
        ModuleQueries Register(CapabilityContract c) =>
            new("sample", [contract.Definition], new FixtureOperations([new(c, read)], []));
        Assert.Single(Register(contract).Operations);
        foreach (var invalid in new[] {
            contract with { Institution = "another" }, contract with { Definition = new("other", "Absent") },
            contract with { Kind = OperationKind.Command }, contract with { Permission = "" },
            contract with { Scope = " " }, contract with { AuthorizeAsync = null! },
            contract with { Constraints = "" }, contract with { Input = [new("bad key", FieldType.Integer)] },
            contract with { Input = [new("id", FieldType.String), new("ID", FieldType.String)] },
            contract with { Output = new("Empty", []) }, contract with { Output = new("Bad", [new("x", (FieldType)55)]) }
        }) Assert.Throws<InvalidDataException>(() => Register(invalid));
        Assert.Throws<InvalidDataException>(() => new ModuleQueries("sample", [contract.Definition],
            new FixtureOperations([new(contract, null!)], [])));
        Assert.Throws<InvalidDataException>(() => new ModuleQueries("sample", [contract.Definition],
            new FixtureOperations([new(contract, read)], [new(contract with { Kind = OperationKind.Command }, read)])));
    }
}
