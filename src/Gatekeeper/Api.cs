using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace Gatekeeper;

public static class Api
{
    record LoginReq(string Name, string Password);
    record UserReq(string Name, string Password, bool IsAdmin);
    record PayReq(decimal Amount, string Method, string? Note, bool CheckIn);
    record SettingsReq(string? Token, string? Cookie);
    record Val<T>(T Value);

    public static void Map(WebApplication app)
    {
        // Failures (bad link, start.gg errors, validation) reach the browser as plain text
        app.UseExceptionHandler(e => e.Run(async c =>
        {
            c.Response.StatusCode = 400;
            await c.Response.WriteAsync(c.Features.Get<IExceptionHandlerFeature>()!.Error.Message);
        }));
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/", () => Results.Stream(typeof(Api).Assembly.GetManifestResourceStream("index.html")!, "text/html"));
        app.MapPost("/api/login", async (LoginReq r, Gate g, HttpContext c) =>
        {
            // The first admin can only be created from this machine (or in the desktop window)
            var local = c.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
            if (await g.Login(r.Name, r.Password, allowSetup: local) is not { } u) return Results.Unauthorized();
            Claim[] claims = [new(ClaimTypes.Name, u.Name), new(ClaimTypes.Role, u.IsAdmin ? "admin" : "staff")];
            await c.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")));
            return Results.Ok();
        });
        app.MapPost("/api/logout", (HttpContext c) => c.SignOutAsync());

        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/state", async (Gate g, ClaimsPrincipal u) => new { user = u.Identity!.Name, isAdmin = u.IsInRole("admin"), state = await g.State() });
        api.MapPost("/sync", (Gate g) => g.Sync());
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
        admin.MapPost("/import", (Val<string> v, Gate g) => g.Sync(v.Value));
        admin.MapDelete("/players/{id}/payments/{payment}", (long id, int payment, Gate g) => g.Edit(id, p => p.Void(payment)));
        admin.MapGet("/settings", async (Gate g) => { var c = await g.Settings(); return new { hasToken = c.Token != "", hasCookie = c.Cookie != "" }; });
        admin.MapPut("/settings", (SettingsReq r, Gate g) => g.SaveSettings(r.Token, r.Cookie));
        admin.MapGet("/users", (Gate g) => g.Users());
        admin.MapPost("/users", (UserReq r, Gate g) => g.SaveUser(r.Name, r.Password, r.IsAdmin));
        admin.MapDelete("/users/{id}", (int id, Gate g) => g.DeleteUser(id));
    }
}
