using System.Security.Claims;
using Ghostman.Core.Sharing;
using Microsoft.AspNetCore.Authentication;

namespace Ghostman.Server;

/// <summary>The HTTP surface (ADR 0020). Every route needs a signed-in user; the rules live in <see cref="SharedStore"/>.</summary>
public static class ServerApp
{
    /// <summary>Builds the app. <paramref name="auth"/> registers the Bearer scheme (Entra JWT in production, a stub in tests).</summary>
    public static WebApplication Build(string[] args, SharedStore store, Action<AuthenticationBuilder> auth)
    {
        var builder = WebApplication.CreateBuilder(args);
        auth(builder.Services.AddAuthentication("Bearer"));
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        app.Use(async (ctx, next) =>
        {
            try { await next(); }
            catch (AccessDeniedException e) { await Fail(ctx, e.Message.StartsWith("No such") ? 404 : 403, e.Message); }
            catch (InvalidInputException e) { await Fail(ctx, 400, e.Message); }
        });

        var api = app.MapGroup("/collections").RequireAuthorization();
        api.MapPost("/", (ClaimsPrincipal p, NameBody b) => Results.Ok(new { id = store.Create(Who(p), b.Name) }));
        api.MapGet("/", (ClaimsPrincipal p) => Results.Ok(store.List(Who(p))));
        api.MapDelete("/{id}", (ClaimsPrincipal p, string id) => { store.Delete(Who(p), id); return Results.NoContent(); });
        api.MapGet("/{id}/members", (ClaimsPrincipal p, string id) => Results.Ok(store.Members(Who(p), id)));
        api.MapPost("/{id}/members", (ClaimsPrincipal p, string id, EmailBody b) => { store.Invite(Who(p), id, b.Email); return Results.NoContent(); });
        // "me" stands for the caller, so a member can leave without knowing which address the token carries.
        api.MapDelete("/{id}/members/{email}", (ClaimsPrincipal p, string id, string email) =>
        {
            var user = Who(p);
            store.RemoveMember(user, id, email == "me" ? user.Email : email);
            return Results.NoContent();
        });
        api.MapGet("/{id}/changes", (ClaimsPrincipal p, string id, long? since) => Results.Ok(store.Pull(Who(p), id, since ?? 0)));
        api.MapPost("/{id}/changes", (ClaimsPrincipal p, string id, List<RequestChange> changes) => Results.Ok(store.Push(Who(p), id, changes)));
        return app;
    }

    record NameBody(string Name);
    record EmailBody(string Email);

    // Entra v2 tokens: oid is the stable user id; the address is in email, or preferred_username when the optional claim is off.
    static User Who(ClaimsPrincipal p) => new(
        p.FindFirstValue("oid") ?? p.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
        p.FindFirstValue("email") ?? p.FindFirstValue("preferred_username") ?? "");

    static Task Fail(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsync(message);
    }
}
