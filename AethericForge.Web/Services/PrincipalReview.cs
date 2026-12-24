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
        if (decision.Action == ReviewAction.AdmitHuman && !shell.HasModule(HumanOnboarding.Office))
            throw new UnauthorizedAccessException();
        var path = PrincipalRequests.RequiredPath(config, "Campus:ReviewSocket");
        using var handler = new SocketsHttpHandler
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
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var response = await client.PostAsJsonAsync("http://localhost/decision",
            new ReviewCommand(decision, reviewer), context.RequestAborted);
        response.EnsureSuccessStatusCode();
    }
}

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
