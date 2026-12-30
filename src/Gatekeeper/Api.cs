using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Gatekeeper;

public static class Api
{
    record LoginReq(string? Name, string Pin);
    record UserReq(string Name, string Pin, bool IsAdmin);
    record PayReq(decimal Amount, string Method, string? Note, bool CheckIn);
    record SettingsReq(string? Token, string? Cookie, int TimeoutSeconds, bool LockAfterChange);
    record Val<T>(T Value);

    public static void Map(WebApplication app)
    {
        // Failures (bad link, Start.GG errors, validation) reach the browser as plain text
        app.UseExceptionHandler(e => e.Run(async c =>
        {
            c.Response.StatusCode = 400;
            await c.Response.WriteAsync(c.Features.Get<IExceptionHandlerFeature>()!.Error.Message);
        }));
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/", () => Results.Stream(typeof(Api).Assembly.GetManifestResourceStream("index.html")!, "text/html"));
        // The first admin can only be created from this machine (or in the desktop window)
        static bool Local(HttpContext c) => c.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
        app.MapGet("/api/login", async (Gate g, HttpContext c) =>
        {
            var (needsSetup, timeoutSeconds) = await g.LoginInfo();
            return new { timeoutSeconds, setup = Local(c) && needsSetup };
        });
        app.MapPost("/api/login", async (LoginReq r, Gate g, HttpContext c) =>
        {
            if (await g.Login(r.Pin, Local(c) ? r.Name : null, c.Connection.RemoteIpAddress?.ToString() ?? "") is not { } u) return Results.Unauthorized();
            Claim[] claims = [new(ClaimTypes.Name, u.Name), new(ClaimTypes.Role, u.IsAdmin ? "admin" : "staff")];
            await c.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")));
            return Results.Ok();
        });
        app.MapPost("/api/logout", (HttpContext c) => c.SignOutAsync());

        var api = app.MapGroup("/api").RequireAuthorization();
        // With "PIN after every change" on, a change to a player ends the session that made it
        api.AddEndpointFilter(async (ctx, next) =>
        {
            var result = await next(ctx);
            var http = ctx.HttpContext;
            if (http.Request.Path.StartsWithSegments("/api/players") && (await http.RequestServices.GetRequiredService<Gate>().Settings()).LockAfterChange)
                await http.SignOutAsync();
            return result;
        });
        // v is the version the browser already has: nothing is sent back when it is still current
        api.MapGet("/state", async (int? v, Gate g, ClaimsPrincipal u) => g.Version is var version && v == version ? Results.NoContent()
            : Results.Ok(new { user = u.Identity!.Name, isAdmin = u.IsInRole("admin"), version, state = await g.State() }));
        api.MapPost("/sync", (Gate g) => g.Sync());
        // ids is a comma-separated list of tournaments (0 = the loaded one); none means all of them
        static int[]? Ids(string? ids) => string.IsNullOrEmpty(ids) ? null : ids.Split(',').Select(int.Parse).ToArray();
        api.MapGet("/report", (string? ids, Gate g) => g.Report(Ids(ids)));
        api.MapGet("/export", async (string? ids, bool report, Gate g) =>
            Results.File(await g.Export(Ids(ids), report), "text/csv", report ? "gatekeeper-report.csv" : "gatekeeper-players.csv"));
        api.MapPost("/players/{id}/pay", (long id, PayReq r, Gate g, ClaimsPrincipal u) => g.Edit(id, p =>
        {
            p.Pay(r.Amount, r.Method, r.Note ?? "", u.Identity!.Name!);
            if (r.CheckIn) p.SetCheckIn(true);
        }));
        api.MapPut("/players/{id}/owed", (long id, Val<decimal?> v, Gate g) => g.Edit(id, p => p.SetOwed(v.Value)));
        api.MapPut("/players/{id}/checkin", (long id, Val<bool?> v, Gate g) => g.Edit(id, p => p.SetCheckIn(v.Value)));
        api.MapPut("/players/{id}/note", (long id, Val<string> v, Gate g) => g.Edit(id, p => p.Note = v.Value));
        api.MapPost("/players/{id}/reset", (long id, Gate g) => g.Edit(id, p => p.FollowRemote()));
        api.MapPost("/players/{id}/keep", (long id, Gate g) => g.Edit(id, p => p.KeepLocal()));

        var admin = api.MapGroup("").RequireAuthorization(p => p.RequireRole("admin"));
        admin.MapDelete("/archive/{id}", (int id, Gate g) => g.RemoveArchive(id));
        admin.MapPost("/import", (Val<string> v, Gate g) => g.Sync(v.Value));
        admin.MapDelete("/players/{id}/payments/{payment}", (long id, int payment, Gate g) => g.Edit(id, p => p.Void(payment)));
        admin.MapGet("/settings", async (Gate g) => { var c = await g.Settings(); return new { hasToken = c.Token != "", hasCookie = c.Cookie != "" }; });
        admin.MapPut("/settings", async (SettingsReq r, Gate g) =>
        {
            await g.SaveSettings(r.Token, r.Cookie);
            await g.SaveSecurity(r.TimeoutSeconds, r.LockAfterChange);
        });
        admin.MapGet("/users", (Gate g) => g.Users());
        admin.MapPost("/users", (UserReq r, Gate g) => g.SaveUser(r.Name, r.Pin, r.IsAdmin));
        admin.MapDelete("/users/{id}", (int id, Gate g) => g.DeleteUser(id));
    }
}
