using AethericForge.Web.Components.Pages;
using AethericForge.Web.Hosting;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AethericForge.Web.Tests;

public class CampusDirectoryTests
{
    private static async Task<string> Render(ShellNavigation shell)
    {
        using var services = new ServiceCollection().AddSingleton(shell).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CampusHome>()).ToHtmlString());
    }

    [Fact]
    public async Task Directory_lists_loaded_workspaces_and_backend_services_without_dead_links()
    {
        var html = await Render(new ShellNavigation(true, new HashSet<string> { "library", "archive", "world-forge" }));
        Assert.Contains("href=\"/library\"", html);
        Assert.Contains("href=\"/world-forge\"", html);
        Assert.Contains("Archive", html);
        Assert.Contains("Registry", html);
        Assert.Contains("Post Office", html);
        Assert.DoesNotContain("href=\"/archive\"", html);
        Assert.DoesNotContain("href=\"/registry\"", html);
        Assert.DoesNotContain("Decisions", html);
        Assert.DoesNotContain("Parallel You", html);
    }

    [Fact]
    public async Task Directory_does_not_advertise_unactivated_world_forge()
    {
        var html = await Render(new ShellNavigation(true, new HashSet<string> { "library", "archive" }));
        Assert.DoesNotContain("World Forge", html);
    }

    [Fact]
    public async Task Public_only_host_does_not_render_campus_directory()
    {
        var html = await Render(new ShellNavigation(false, new HashSet<string> { "parallel-you" }));
        Assert.DoesNotContain("Institutions", html);
        Assert.DoesNotContain("href=\"/campus/apply\"", html);
    }
}
