using Aetheric.Provisioning.Engine;
using Aetheric.Provisioning.MongoDb;
using System.Reflection;
using AethericForge.Runtime.Abstractions.Interfaces.Institutions;
using AethericForge.Runtime.Institutions.Abstractions.Builders;
using AethericForge.Runtime.Institutions.Campus;
using AethericForge.Web.Hosting;
using AethericForge.Web.Hosting.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AethericForge.Web.Tests;

public class ExternalRelationsTests
{
    private static string Manifest => Path.Combine(AppContext.BaseDirectory, "modules/external-relations/module.json");

    [Fact]
    public async Task DisabledShellHasNoDiscoveryEndpoints()
    {
        Assert.DoesNotContain(await Routes(null), path => path.StartsWith("/external-relations"));
    }

    private static async Task<string[]> Routes(GitInstitutionWebModule? module)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        await using var app = builder.Build();
        var components = app.MapRazorComponents<Components.App>().AddInteractiveServerRenderMode();
        if (module != null) components.AddAdditionalAssemblies(module.WebAssembly);
        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints)
            .OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToArray();
    }

    [Fact]
    public async Task GitRevisionMountsOnFederationWithAuthenticatedRoutes()
    {
        var module = await GitInstitutionWebModule.LoadBundledAsync(Manifest, "external-relations");
        var routes = await Routes(module);
        Assert.Equal(new Version(0, 3, 0, 0), module.WebAssembly.GetName().Version);
        Assert.NotNull(module.WebAssembly.GetType("ExternalRelations.Planning"));
        Assert.Contains("/external-relations", routes);
        Assert.Contains("/external-relations/{Id}", routes);
        Assert.Contains("/external-relations/engagements", routes);
        Assert.Contains("/external-relations/engagements/{Id}", routes);
        Assert.Contains("/external-relations/engagements/new/{Subject}/{PlanKey}", routes);
        var pages = module.WebAssembly.GetTypes().Where(t => t.GetCustomAttributes<RouteAttribute>().Any());
        Assert.All(pages, page => Assert.Equal("ExternalRelations.Administrator", page.GetCustomAttribute<AuthorizeAttribute>()!.Policy));
        var resource = module.Definition.Bindings.Resources["discovery"];
        Assert.Equal("mongodb", resource.Provider);
        Assert.Equal("owned", module.Definition.Requirements.Resources.Single().Ownership);
        // Pure validation only. Never execute the plan or contact a provisioning server.
        using var mongo = new MongoDbResourceProvider(new("unused.invalid", 27017, "synthetic", "synthetic"));
        var definition = module.Definition;
        var plan = new ProvisioningPlanner([mongo]).Plan(new(definition.Requirements, definition.Bindings,
            new ParentContext("federation", "local"), definition.Source.Definition.Provenance,
            definition.Source.Bindings.Provenance));
        Assert.True(plan.IsValid, string.Join(", ", plan.Issues.Select(issue => issue.Code)));
        Assert.Equal(StepKind.ProvisionOwned, Assert.Single(plan.Plan!.Steps).Kind);
        var deployment = InstitutionDeploymentAttempt.Identity(module.Source.Repository, module.Source.Id, definition.Bindings.Environment);
        Assert.Equal("37606675a1aef82cdd8a3f27ebec922f4a1628ff7243903d6cf4b7bacacde93b", deployment);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ExternalRelations:OwnerDeploymentId"] = "faculty",
            ["ExternalRelations:ExpectedOwnerDeploymentId"] = "faculty",
            ["ExternalRelations:DeploymentId"] = deployment,
            ["ExternalRelations:ExpectedDatabase"] = resource.Settings["database"],
            ["ExternalRelations:MongoDb:DatabaseName"] = "external_relations",
            ["ExternalRelations:MongoDb:Host"] = "unused.example",
            ["ExternalRelations:MongoDb:Username"] = "external-relations-discovery",
            ["ExternalRelations:MongoDb:Password"] = "synthetic"
        }).Build();
        var services = new ServiceCollection().AddLogging();
        IFederationFaculty? faculty = null;
        config["ExternalRelations:OwnerDeploymentId"] = "other";
        Assert.IsType<InvalidOperationException>(Assert.Throws<TargetInvocationException>(
            () => module.ConfigureServices(services, config, _ => faculty)).InnerException);
        config["ExternalRelations:OwnerDeploymentId"] = "faculty";
        module.ConfigureServices(services, config, _ => faculty);
        using var provider = services.BuildServiceProvider();
        var template = InstitutionTemplateBuilder.Create().WithDescriptor("Campus", new Version(1,0,0), "Test").Build();
        var campus = new Campus(new CampusContext(template, provider));
        faculty = campus.RegisterFaculty<IFederationFaculty>((InstitutionTemplate)template, provider,
            "Federation", "Envoy", static (context, dean) => new FederationFaculty(context, dean));
        module.Register(faculty, provider);
        Assert.Same(faculty, campus.Resolve<IFederationFaculty>().ResolveOrganization<IOrganization>("external-relations").Context.Owner);
        Assert.False(campus.TryResolveOrganization<IOrganization>("external-relations", out _));
    }
}
