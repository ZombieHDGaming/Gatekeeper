using Avalonia;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Velopack;

namespace Gatekeeper;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        VelopackApp.Build().Run(); // lets the installer and updater run their install, update and uninstall steps

        // The web server (API + browser UI) and the 30 second sync run in-process; the desktop window uses the same Gate.
        // --headless runs the server alone. GATEKEEPER_DATA and GATEKEEPER_URL override where data lives and what to listen on.
        var dir = Environment.GetEnvironmentVariable("GATEKEEPER_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gatekeeper");
        var url = Environment.GetEnvironmentVariable("GATEKEEPER_URL") ?? "http://0.0.0.0:5080";
        Directory.CreateDirectory(dir);

        WebApplication? app = null;
        FileStream? only = null; // held open for as long as this copy runs, so a second copy can tell
        string? problem = null;
        try
        {
            only = new FileStream(Path.Combine(dir, "gatekeeper.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try { (app = Build(args, dir, url)).Start(); }
            catch (IOException) { problem = $"Gatekeeper can't start: another program is already using {url}."; }
        }
        catch (IOException) { problem = "Gatekeeper is already running on this computer."; }

        if (!args.Contains("--headless"))
            AppBuilder.Configure(() => new App(app?.Services.GetRequiredService<Gate>(), problem)).UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        else if (problem == null) app!.WaitForShutdown();
        else Console.Error.WriteLine(problem);
        app?.StopAsync().Wait();
        only?.Dispose();
    }

    static WebApplication Build(string[] args, string dir, string url)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls(url);
        builder.Services.AddDbContextFactory<Db>(o => o.UseSqlite($"Data Source={Path.Combine(dir, "gatekeeper.db")}"));
        builder.Services.AddSingleton(new StartGg(new HttpClient()));
        builder.Services.AddSingleton<Gate>();
        builder.Services.AddHostedService<SyncWorker>();
        builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("Cookies").AddCookie(o =>
        {
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.ExpireTimeSpan = TimeSpan.FromHours(12);
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
        });

        var app = builder.Build();
        using (var db = app.Services.GetRequiredService<IDbContextFactory<Db>>().CreateDbContext()) db.Database.Migrate();
        Api.Map(app);
        return app;
    }
}
