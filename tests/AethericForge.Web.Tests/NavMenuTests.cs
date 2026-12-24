using AethericForge.Web.Components.Layout;
using AethericForge.Web.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AethericForge.Web.Tests;

public class NavMenuTests
{
    private static async Task<string> Render(ShellNavigation shell, bool campusArea = false, bool administrator = false, bool viewAsUser = false, bool authenticated = false)
    {
        using var services = new ServiceCollection().AddSingleton(shell).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<NavMenu>(ParameterView.FromDictionary(new Dictionary<string, object?>
            { [nameof(NavMenu.CampusArea)] = campusArea, [nameof(NavMenu.IsAdministrator)] = administrator,
              [nameof(NavMenu.IsAuthenticated)] = authenticated, [nameof(NavMenu.ViewAsUser)] = viewAsUser }))).ToHtmlString());
    }

    [Fact]
    public async Task Identity_link_requires_authenticated_campus_navigation()
    {
        var shell = new ShellNavigation(true, new HashSet<string>());
        Assert.Contains("/campus/identity", await Render(shell, true, authenticated: true));
        Assert.DoesNotContain("/campus/identity", await Render(shell, true));
        Assert.DoesNotContain("/campus/identity", await Render(shell, false, authenticated: true));
    }

    [Fact]
    public async Task External_relations_requires_Campus_administrator_view_and_loaded_module()
    {
        var shell = new ShellNavigation(true, new HashSet<string> { "external-relations" });
        Assert.Contains("/external-relations", await Render(shell, true, true));
        Assert.DoesNotContain("/external-relations", await Render(shell, false, true));
        Assert.DoesNotContain("/external-relations", await Render(shell, true, false));
        Assert.DoesNotContain("/external-relations", await Render(shell, true, true, true));
        Assert.DoesNotContain("/external-relations", await Render(new ShellNavigation(true, new HashSet<string>()), true, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Public_navigation_only_links_to_public_facing_loaded_modules(bool fullCampus)
    {
        var html = await Render(new ShellNavigation(fullCampus, new HashSet<string> { "parallel-you", "library", "archive", "decisions", "world-forge" }), administrator: true);
        Assert.Contains("href=\"/parallel-you\"", html);
        foreach (var path in new[] { "/library", "/archive", "/world-forge", "/decisions", "/talent", "/operations", "/campus/apply", "/campus/admin/membership", "/campus-workshop" })
            Assert.DoesNotContain($"href=\"{path}\"", html);
        Assert.Equal(fullCampus, html.Contains("href=\"/campus\""));
    }

    [Fact]
    public async Task Unloaded_public_institution_is_hidden()
    {
        var html = await Render(new ShellNavigation(false, new HashSet<string>()), campusArea: true);
        Assert.DoesNotContain("href=\"/parallel-you\"", html);
        Assert.DoesNotContain("href=\"/campus\"", html);
    }

    [Fact]
    public async Task Campus_navigation_links_to_active_workspaces_and_not_backend_routes()
    {
        var html = await Render(new ShellNavigation(true, new HashSet<string> { "library", "archive", "decisions", "world-forge" }), campusArea: true, administrator: true);
        foreach (var path in new[] { "/campus", "/library", "/decisions", "/world-forge", "/talent", "/operations", "/campus/apply", "/campus-workshop", "/campus/admin/membership", "/campus/admin/principals" })
            Assert.Contains($"href=\"{path}\"", html);
        Assert.DoesNotContain("href=\"/archive\"", html);
        Assert.DoesNotContain("href=\"/parallel-you\"", html);
        Assert.DoesNotContain("href=\"/#mission\"", html);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Management_links_are_hidden_from_users_and_view_as_user(bool administrator, bool viewAsUser)
    {
        var html = await Render(new ShellNavigation(true, new HashSet<string>()), campusArea: true, administrator: administrator, viewAsUser: viewAsUser);
        Assert.DoesNotContain("href=\"/talent\"", html);
        Assert.DoesNotContain("href=\"/operations\"", html);
        Assert.DoesNotContain("href=\"/campus/admin/membership\"", html);
        Assert.DoesNotContain("href=\"/campus/admin/principals\"", html);
    }

    [Theory]
    [InlineData("/campus", true)]
    [InlineData("/Campus", true)]
    [InlineData("campus/apply?source=home", true)]
    [InlineData("/campus-workshop", true)]
    [InlineData("/talent/example", true)]
    [InlineData("/operations", true)]
    [InlineData("/projects", false)]
    [InlineData("/", false)]
    [InlineData("/campus-other", false)]
    [InlineData("/parallel-you", false)]
    public void Campus_navigation_scope_is_path_segment_based(string path, bool expected)
    {
        Assert.Equal(expected, new ShellNavigation(true, new HashSet<string>()).IsCampusPath(path));
        Assert.False(new ShellNavigation(false, new HashSet<string>()).IsCampusPath(path));
    }
}
