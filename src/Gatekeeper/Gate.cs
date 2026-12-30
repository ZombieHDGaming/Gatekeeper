using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Gatekeeper;

public record State(string Name, string Slug, DateTimeOffset? LastSync, string Error, string Account, int TimeoutMinutes, bool LockAfterChange, List<Player> Players);

/// <summary>Everything both UIs do. One operation at a time, each on its own DbContext.</summary>
public class Gate(IDbContextFactory<Db> dbs, StartGg gg)
{
    readonly SemaphoreSlim _lock = new(1, 1);
    readonly PasswordHasher<User> _hasher = new();

    /// <summary>Raised after any change, on whichever thread made it.</summary>
    public event Action? Changed;

    async Task<T> Run<T>(Func<Db, Task<T>> work)
    {
        await _lock.WaitAsync();
        try
        {
            await using var db = await dbs.CreateDbContextAsync();
            var result = await work(db);
            if (await db.SaveChangesAsync() > 0) Changed?.Invoke();
            return result;
        }
        finally { _lock.Release(); }
    }

    static async Task<Config> Cfg(Db db) => await db.Config.FindAsync(1) ?? db.Add(new Config { Id = 1 }).Entity;

    public Task<State> State() => Run(async db =>
    {
        var c = await Cfg(db);
        return new State(c.Name, c.Slug, c.LastSync, c.Error, c.Account, c.TimeoutMinutes, c.LockAfterChange, await db.Players.Include(p => p.Payments).OrderBy(p => p.Tag.ToLower()).ToListAsync());
    });

    public Task Edit(long playerId, Action<Player> change) => Run(async db =>
    {
        change(await db.Players.Include(p => p.Payments).FirstAsync(p => p.Id == playerId));
        return 0;
    });

    /// <summary>
    /// Pulls from start.gg. With a link, imports that tournament: a different one from the current replaces it,
    /// after the database is copied to a backup file next to it. Errors are stored for display and rethrown.
    /// </summary>
    public async Task Sync(string? link = null)
    {
        var cfg = await Run(Cfg);
        if (link == null && cfg.Slug == "") return;
        try
        {
            var t = await gg.Fetch(link == null ? cfg.Slug : await gg.ResolveSlug(link), cfg.Token, cfg.Cookie);
            await Run(async db =>
            {
                var c = await Cfg(db);
                if (c.TournamentId != null && c.TournamentId != t.Id)
                {
                    if (link == null) return 0; // a timed sync that raced with an import of another tournament
                    var backup = Path.ChangeExtension(db.Database.GetDbConnection().DataSource, $"{c.Slug.Split('/')[^1]}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                    await db.Database.ExecuteSqlAsync($"VACUUM INTO {backup}");
                    await db.Payments.ExecuteDeleteAsync();
                    await db.Players.ExecuteDeleteAsync();
                }
                (c.TournamentId, c.Name, c.Slug, c.LastSync, c.Error) = (t.Id, t.Name, t.Slug, DateTimeOffset.UtcNow, t.Warning);
                var players = await db.Players.ToDictionaryAsync(p => p.Id);
                foreach (var p in players.Values) p.Removed = true;
                foreach (var r in t.Players)
                    (players.GetValueOrDefault(r.Id) ?? db.Add(new Player { Id = r.Id }).Entity).Merge(r);
                return 0;
            });
        }
        catch (Exception e)
        {
            await Run(async db => (await Cfg(db)).Error = e.Message);
            throw;
        }
    }

    readonly Dictionary<string, (int Count, DateTime Until)> _failures = [];

    /// <summary>
    /// The user if the PIN matches. With setup allowed and no users yet, creates the first admin.
    /// A PIN is short, so five wrong ones in a row lock that name for a minute.
    /// </summary>
    public Task<User?> Login(string name, string pin, bool allowSetup = false) => Run(async db =>
    {
        if (allowSetup && !await db.Users.AnyAsync()) return await Save(db, name, pin, true);
        var tries = _failures.GetValueOrDefault(name);
        if (tries.Until > DateTime.UtcNow) throw new InvalidOperationException("Too many wrong PINs. Try again in a minute.");
        var u = await db.Users.FirstOrDefaultAsync(x => x.Name == name);
        if (u != null && _hasher.VerifyHashedPassword(u, u.Hash, pin) != PasswordVerificationResult.Failed) { _failures.Remove(name); return u; }
        _failures[name] = tries.Count >= 4 ? (0, DateTime.UtcNow.AddMinutes(1)) : (tries.Count + 1, default);
        return null;
    });

    /// <summary>What the sign-in screen shows before anyone is signed in.</summary>
    public Task<(List<string> Names, int TimeoutMinutes)> LoginInfo() => Run(async db =>
        (await db.Users.OrderBy(u => u.Name).Select(u => u.Name).ToListAsync(), (await Cfg(db)).TimeoutMinutes));

    public Task<List<User>> Users() => Run(db => db.Users.OrderBy(u => u.Name).ToListAsync());

    /// <summary>Creates the user, or resets the PIN and role of an existing one.</summary>
    public Task<User?> SaveUser(string name, string pin, bool isAdmin) => Run(db => Save(db, name, pin, isAdmin));

    async Task<User?> Save(Db db, string name, string pin, bool isAdmin)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Enter a name");
        if (pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit)) throw new ArgumentException("A PIN is 4 to 8 digits");
        name = name.Trim();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Name == name) ?? db.Add(new User { Name = name }).Entity;
        (u.Hash, u.IsAdmin) = (_hasher.HashPassword(u, pin), isAdmin);
        return u;
    }

    public Task DeleteUser(int id) => Run(async db =>
    {
        var u = await db.Users.FirstAsync(x => x.Id == id);
        if (u.IsAdmin && await db.Users.CountAsync(x => x.IsAdmin) == 1) throw new InvalidOperationException("Can't delete the last admin");
        db.Remove(u);
        return 0;
    });

    public Task<Config> Settings() => Run(Cfg);

    /// <summary>null leaves a value unchanged. A cookie set here replaces a start.gg sign-in.</summary>
    public Task SaveSettings(string? token, string? cookie, string account = "") => Run(async db =>
    {
        var c = await Cfg(db);
        (c.Token, c.Cookie, c.Account) = (token?.Trim() ?? c.Token, cookie?.Trim() ?? c.Cookie, cookie == null ? c.Account : account);
        return 0;
    });

    public Task SaveSecurity(int timeoutMinutes, bool lockAfterChange) => Run(async db =>
    {
        var c = await Cfg(db);
        (c.TimeoutMinutes, c.LockAfterChange) = (Math.Clamp(timeoutMinutes, 1, 720), lockAfterChange);
        return 0;
    });

    /// <summary>Stores the cookie if start.gg says it's a signed-in session, and returns the account's name.</summary>
    public async Task<string?> SignIn(string cookie)
    {
        if (await gg.WhoAmI(cookie) is not { } account) return null;
        await SaveSettings(null, cookie, account);
        return account;
    }
}

public class SyncWorker(Gate gate) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try { await gate.Sync(); } catch { /* stored in Config.Error and shown in the UIs */ }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
