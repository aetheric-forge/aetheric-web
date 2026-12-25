using System.Net.Sockets;
using System.Text.Json;
using AethericForge.Runtime.Institutions.Campus.Participation;
using AethericForge.Web.Hosting;
using Microsoft.AspNetCore.Authorization;

namespace AethericForge.Web.Services;

public sealed class PrincipalReview(IConfiguration config, ShellNavigation shell, IAuthorizationService authorization)
{
    public const string Route = "/campus/admin/principals";

    private async Task<ExternalIdentity> AuthorizeAsync(HttpContext context)
    {
        if (!shell.FullCampus || context.Request.Cookies[ForgeAuthenticationExtensions.ViewAsUserCookieName] == "1"
            || !(await authorization.AuthorizeAsync(context.User, ForgeAuthorizationExtensions.AdministratorPolicy)).Succeeded)
            throw new UnauthorizedAccessException();
        return HumanOnboarding.Session(context.User).Identity;
    }

    public async Task<PrincipalInbox> ListAsync(HttpContext context)
    {
        await AuthorizeAsync(context);
        return await new PrincipalRequests(config).ListAsync(context.RequestAborted);
    }

    public async Task SubmitAsync(HttpContext context, PrincipalDecision decision)
    {
        var reviewer = await AuthorizeAsync(context);
        if (decision.Action == ReviewAction.AdmitHuman && !shell.HasModule(
            await new PrincipalRequests(config).AdmissionInstitutionAsync(decision, context.RequestAborted)))
            throw new UnauthorizedAccessException();
        using var client = Connect();
        using var response = await client.PostAsJsonAsync("http://localhost/decision",
            new ReviewCommand(decision, reviewer), context.RequestAborted);
        response.EnsureSuccessStatusCode();
    }

    public async Task<bool> SupportsAgentsAsync(HttpContext context)
    {
        await AuthorizeAsync(context);
        using var client = Connect();
        try
        {
            using var response = await client.GetAsync("http://localhost/agent-admission", context.RequestAborted);
            return response.StatusCode == System.Net.HttpStatusCode.NoContent;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { return false; }
    }

    public async Task<Guid> AdmitAgentAsync(HttpContext context, AgentAdmission admission)
    {
        var reviewer = await AuthorizeAsync(context);
        if (!shell.HasModule(admission.Institution)) throw new UnauthorizedAccessException();
        using var client = Connect();
        using var response = await client.PostAsJsonAsync("http://localhost/agent-admission",
            new AgentReviewCommand(admission, reviewer), context.RequestAborted);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Guid>(context.RequestAborted);
    }

    private HttpClient Connect()
    {
        var path = PrincipalRequests.RequiredPath(config, "Campus:ReviewSocket");
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

}

public record AgentReviewCommand(AgentAdmission Admission, ExternalIdentity Reviewer);
public record ReviewCommand(PrincipalDecision Decision, ExternalIdentity Reviewer);

public static class PrincipalReviewer
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var path = PrincipalRequests.RequiredPath(builder.Configuration, "Campus:ReviewSocket");
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        // Dedicated private directory shared only with the trusted Campus web host.
        if (!path.EndsWith("/review.sock", StringComparison.Ordinal))
            throw new InvalidOperationException("Expected a dedicated review.sock path.");
        File.Delete(path);
        builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(path));
        var store = new PrincipalRequests(builder.Configuration);
        var app = builder.Build();
        app.MapGet("/agent-admission", () => Results.NoContent());
        app.MapPost("/agent-admission", async (AgentReviewCommand command, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await store.AdmitAgentAsync(command.Admission, command.Reviewer, ct));
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException
                or FileNotFoundException or JsonException)
            {
                return Results.Conflict();
            }
        });
        app.MapPost("/decision", async (ReviewCommand command, CancellationToken ct) =>
        {
            try
            {
                await store.DecideAsync(command.Decision, command.Reviewer, ct);
                return Results.NoContent();
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException
                or FileNotFoundException or JsonException)
            {
                return Results.Conflict();
            }
        });
        return app;
    }
}
