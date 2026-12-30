using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;

namespace Gatekeeper;

public class User
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    [JsonIgnore] public string Hash { get; set; } = "";
    public bool IsAdmin { get; set; }
}

/// <summary>Single row: Start.GG credentials and the one tournament being tracked.</summary>
public class Config
{
    public int Id { get; set; }
    public string Token { get; set; } = "";
    public string Cookie { get; set; } = "";
    /// <summary>Who the cookie is signed in as; empty when it was pasted by hand or there is none.</summary>
    public string Account { get; set; } = "";
    public long? TournamentId { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    /// <summary>When the tournament starts, from Start.GG.</summary>
    public DateTimeOffset? Date { get; set; }
    public DateTimeOffset? LastSync { get; set; }
    public string Error { get; set; } = "";
    /// <summary>Seconds without activity before a UI returns to the sign-in screen.</summary>
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Return to the sign-in screen after every change to a player.</summary>
    public bool LockAfterChange { get; set; }
}

public record PlayerEvent(long Id, string Name, decimal Fee, bool? Paid);

public class Payment
{
    public int Id { get; set; }
    public long PlayerId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public string Note { get; set; } = "";
    public string By { get; set; } = "";
    public DateTimeOffset At { get; set; }
    [NotMapped] public string Text => $"{At.ToLocalTime():g} · {Amount:$0.00} {Method} · {By}" + (Note == "" ? "" : " · " + Note);
}

/// <summary>
/// A Start.GG participant. Balance/CheckedIn mirror Start.GG and are the only money/check-in fields a sync
/// writes; Local* hold staff edits and win while set. *Seen is the Start.GG value when the edit was made,
/// so a later change on Start.GG shows up as a conflict instead of overwriting.
/// </summary>
public class Player
{
    public long Id { get; set; }
    public string Tag { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Name { get; set; } = "";
    public List<PlayerEvent> Events { get; set; } = [];
    public bool Removed { get; set; }
    public string Note { get; set; } = "";
    public decimal? Balance { get; set; }
    public decimal? LocalOwed { get; set; }
    public decimal? BalanceSeen { get; set; }
    public bool CheckedIn { get; set; }
    public bool? LocalCheckedIn { get; set; }
    public bool CheckedInSeen { get; set; }
    public List<Payment> Payments { get; set; } = [];

    [NotMapped] public decimal Owed => LocalOwed ?? Balance ?? 0;
    [NotMapped] public bool IsCheckedIn => LocalCheckedIn ?? CheckedIn;
    [NotMapped] public bool OwedConflict => LocalOwed != null && Balance != BalanceSeen;
    [NotMapped] public bool CheckInConflict => LocalCheckedIn != null && CheckedIn != CheckedInSeen;
    [NotMapped] public bool HasLocal => LocalOwed != null || LocalCheckedIn != null;
    [NotMapped] public bool Owes => Owed > 0;
    /// <summary>Nothing was recorded at the desk, so nothing is lost if the player goes.</summary>
    [NotMapped] public bool Untouched => !HasLocal && Note == "" && Payments.Count == 0;
    [NotMapped] public bool PaidUp => Owed <= 0 && (LocalOwed ?? Balance) != null;
    [NotMapped] public bool NeedsReview => OwedConflict || CheckInConflict;
    [NotMapped] public string CheckInText => IsCheckedIn ? "Checked in" : "Not arrived";
    [NotMapped] public string CheckInAction => IsCheckedIn ? "Undo check-in" : "Check in";
    [NotMapped] public string Display => (Prefix == "" ? Tag : $"{Prefix} | {Tag}") + (Removed ? " (removed on Start.GG)" : "");
    [NotMapped] public string EventsText => string.Join(" · ", Events.Select(e => e.Name));
    /// <summary>What is owed; once paid up, what was paid (or the entry fees, if it was paid on Start.GG), for reference.</summary>
    [NotMapped] public string OwedText => !Owes && !PaidUp ? "—"
        : (Owes ? Owed : Payments.Sum(x => x.Amount) is > 0 and var paid ? paid : Events.Sum(e => e.Fee)).ToString("$0.00");
    [NotMapped] public string BalanceLabel => Owes ? "OWES" : PaidUp ? "PAID" : "BALANCE";
    [NotMapped] public string ConflictText => string.Join(". ", new[] {
        OwedConflict ? $"Start.GG now says {Balance:$0.00} owed" : null,
        CheckInConflict ? $"Start.GG now says {(CheckedIn ? "checked in" : "not checked in")}" : null }.OfType<string>());

    /// <summary>null = follow Start.GG again.</summary>
    public void SetOwed(decimal? value)
    {
        if (LocalOwed == null) BalanceSeen = Balance;
        LocalOwed = value == Balance ? null : value;
    }

    public void SetCheckIn(bool? value)
    {
        if (LocalCheckedIn == null) CheckedInSeen = CheckedIn;
        LocalCheckedIn = value == CheckedIn ? null : value;
    }

    public void Pay(decimal amount, string method, string note, string by)
    {
        if (amount == 0) throw new ArgumentException("Amount can't be zero");
        Payments.Add(new() { Amount = amount, Method = method, Note = note, By = by, At = DateTimeOffset.UtcNow });
        SetOwed(Owed - amount);
    }

    public void Void(int paymentId)
    {
        var pay = Payments.First(x => x.Id == paymentId);
        Payments.Remove(pay);
        SetOwed(Owed + pay.Amount);
    }

    /// <summary>Drop the local owed and check-in values; the payment history stays.</summary>
    public void FollowRemote() => (LocalOwed, LocalCheckedIn) = (null, null);

    /// <summary>Dismiss conflicts, keeping the local values.</summary>
    public void KeepLocal() => (BalanceSeen, CheckedInSeen) = (Balance, CheckedIn);

    /// <summary>Apply Start.GG's values. Local edits are untouched unless Start.GG now agrees with them.</summary>
    public void Merge(Remote r)
    {
        (Tag, Prefix, Name, Events, CheckedIn, Removed) = (r.Tag, r.Prefix, r.Name, r.Events, r.CheckedIn, false);
        Balance = r.Balance ?? Balance;
        if (LocalOwed == Balance) LocalOwed = null;
        if (LocalCheckedIn == CheckedIn) LocalCheckedIn = null;
    }
}

/// <summary>A tournament that another one replaced: a read-only copy of its players and their payments.</summary>
public class Archive
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset? Date { get; set; }
    /// <summary>The players, with payments, as JSON.</summary>
    public string Players { get; set; } = "";
}

/// <summary>One tournament's totals. Id 0 is the tournament currently loaded, anything else an archived one.</summary>
public record Summary(int Id, string Name, DateTimeOffset? Date, int Players, int CheckedIn, decimal Collected, int Payments, decimal Outstanding, int Owing, decimal PaidOnline)
{
    public bool Current => Id == 0;
    public bool Owes => Outstanding > 0;

    /// <summary>Players removed on Start.GG count for the money taken from them, and nothing else.</summary>
    public static Summary Of(int id, string name, DateTimeOffset? date, List<Player> all)
    {
        var live = all.Where(p => !p.Removed).ToList();
        return new(id, name, date, live.Count, live.Count(p => p.IsCheckedIn),
            all.Sum(p => p.Payments.Sum(x => x.Amount)), all.Sum(p => p.Payments.Count), live.Sum(p => Math.Max(p.Owed, 0)), live.Count(p => p.Owes),
            // Paid-up players' entry fees that were not taken at the desk, so were paid on Start.GG
            live.Where(p => p.PaidUp).Sum(p => Math.Max(p.Events.Sum(e => e.Fee) - p.Payments.Sum(x => x.Amount), 0)));
    }
}

public record Line(string Label, int Count, decimal Amount);
public record Report(List<Summary> Tournaments, List<Line> Methods, List<Line> Staff);

/// <summary>Lets "dotnet ef migrations add" build the model without starting the app.</summary>
public class DbDesign : IDesignTimeDbContextFactory<Db>
{
    public Db CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<Db>().UseSqlite().Options);
}

public class Db(DbContextOptions<Db> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Config> Config => Set<Config>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Archive> Archives => Set<Archive>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Player>().Property(p => p.Id).ValueGeneratedNever();
        b.Entity<Player>().Property(p => p.Events).HasConversion(
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
            s => JsonSerializer.Deserialize<List<PlayerEvent>>(s, JsonSerializerOptions.Default)!,
            new ValueComparer<List<PlayerEvent>>((a, b) => a!.SequenceEqual(b!), v => v.Count, v => v.ToList()));
    }
}
