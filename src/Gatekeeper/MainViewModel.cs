using System.Net;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Gatekeeper;

public partial class MainViewModel : ObservableObject
{
    readonly Gate _gate;
    long? _selectedId;   // survives the list being replaced on refresh
    bool _confirmReplace, _signedOut;
    DateTime _lastActivity = DateTime.UtcNow;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoggedIn), nameof(IsAdmin))] User? _user;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players), nameof(Status), nameof(Warning), nameof(Stats), nameof(SignedIn), nameof(Account))] State? _state;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players))] string _search = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players))] string _filter = "All";
    [ObservableProperty] Player? _selected;
    [ObservableProperty] bool _needsSetup, _showSettings, _newAdmin, _lockAfterChange;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TimeoutText))] int _timeoutMinutes = 15;
    [ObservableProperty] List<string> _loginNames = [];
    [ObservableProperty] string? _loginName;
    [ObservableProperty] string _pin = "", _message = "";
    [ObservableProperty] string _payAmount = "", _payMethod = "Cash", _payNote = "", _owedInput = "", _note = "";
    [ObservableProperty] string _link = "", _token = "", _newName = "", _newPassword = "";
    [ObservableProperty] List<User> _users = [];

    public MainViewModel(Gate gate)
    {
        _gate = gate;
        gate.Changed += () => Dispatcher.UIThread.Post(() => _ = Refresh());
        _ = Lock();
        // Idle check: anything the user does in the window calls Touch()
        DispatcherTimer.Run(() =>
        {
            if (LoggedIn && DateTime.UtcNow - _lastActivity > TimeSpan.FromMinutes(State?.TimeoutMinutes ?? 15)) _ = Lock();
            return true;
        }, TimeSpan.FromSeconds(10));
    }

    public void Touch() => _lastActivity = DateTime.UtcNow;
    public string[] Keys { get; } = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "Clear", "0", "⌫"];
    public string TimeoutText => $"Signs out after {TimeoutMinutes} minutes without activity.";

    /// <summary>Back to the sign-in screen, with the last person still selected so only their PIN is needed.</summary>
    [RelayCommand] Task Lock() => Try(async () =>
    {
        var last = User?.Name ?? LoginName;
        (User, State, ShowSettings, Token, Pin) = (null, null, false, "", "");
        (LoginNames, TimeoutMinutes) = await _gate.LoginInfo();
        NeedsSetup = LoginNames.Count == 0;
        LoginName = NeedsSetup ? "" : LoginNames.Contains(last ?? "") ? last : LoginNames[0];
    });

    [RelayCommand] void Key(string key) => Pin = key switch { "Clear" => "", "⌫" => Pin.Length > 0 ? Pin[..^1] : "", _ => Pin.Length < 8 ? Pin + key : Pin };

    public bool LoggedIn => User != null;
    public bool IsAdmin => User?.IsAdmin == true;
    public bool SignedIn => State is { Account: not "" };
    public string Account => SignedIn ? $"start.gg: signed in as {State!.Account}" : "start.gg: not signed in, so amounts owed aren't syncing";
    public string[] Methods { get; } = ["Cash", "Card", "Venmo", "PayPal", "Zelle", "Other"];
    public string[] Filters { get; } = ["All", "Owing", "Not arrived", "Needs review"];
    public string WebUrl { get; } = $"Browser UI for other devices on this network: http://{Dns.GetHostName()}:5080";

    public List<Player> Players => (State?.Players ?? []).Where(p => Filter switch
        {
            "Owing" => p.Owes,
            "Not arrived" => !p.IsCheckedIn,
            "Needs review" => p.NeedsReview,
            _ => true,
        } && (p.Tag + " " + p.Prefix + " " + p.Name).Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    public string Status => State is not { Slug: not "" } s ? "No tournament imported" : $"{s.Name}  ·  synced {s.LastSync?.ToLocalTime():T}";
    public string Warning => State?.Error ?? "";

    public record Stat(string Label, string Value, string Sub, bool Owes = false, bool PaidUp = false);

    public Stat[] Stats => State?.Players is not { } all ? [] :
    [
        new("PLAYERS", all.Count.ToString(), "registered"),
        new("CHECKED IN", all.Count(p => p.IsCheckedIn).ToString(), $"{all.Count(p => !p.IsCheckedIn)} still to arrive"),
        new("OUTSTANDING", all.Sum(p => Math.Max(p.Owed, 0)).ToString("$0.00"), $"{all.Count(p => p.Owes)} players owe", Owes: all.Any(p => p.Owes)),
        new("COLLECTED", all.Sum(p => p.Payments.Sum(x => x.Amount)).ToString("$0.00"), $"{all.Sum(p => p.Payments.Count)} payments", PaidUp: true),
    ];

    partial void OnSelectedChanged(Player? value)
    {
        if (value == null || value.Id == _selectedId) return;
        _selectedId = value.Id;
        (PayAmount, PayNote, OwedInput, Note) = (Math.Max(value.Owed, 0).ToString("0.00"), "", "", value.Note);
    }

    async Task Try(Func<Task> work)
    {
        try { Message = ""; await work(); }
        catch (Exception e) { Message = e.Message; }
    }

    async Task Refresh()
    {
        if (User == null) return;
        State = await _gate.State();
        Selected = Players.FirstOrDefault(p => p.Id == _selectedId);
        if (IsAdmin) Users = await _gate.Users();
    }

    Task Edit(Action<Player> change) => Try(async () =>
    {
        await _gate.Edit(_selectedId!.Value, change);
        if (State?.LockAfterChange == true) await Lock(); else await Refresh();
    });

    [RelayCommand] Task Login() => Try(async () =>
    {
        User = await _gate.Login(LoginName ?? "", Pin, allowSetup: true) ?? throw new Exception("Wrong PIN");
        Pin = "";
        Touch();
        if (IsAdmin) Token = (await _gate.Settings()).Token;
        await Refresh();
        LockAfterChange = State!.LockAfterChange;
    });

    [RelayCommand] Task Sync() => Try(() => _gate.Sync());

    [RelayCommand] Task Import() => Try(async () =>
    {
        if (State is { Slug: not "" } && !_confirmReplace)
        {
            _confirmReplace = true;
            throw new Exception("A tournament is already loaded. Importing a different one backs up, then clears, its players and payments. Press Import again to confirm.");
        }
        _confirmReplace = false;
        await _gate.Sync(Link);
    });

    [RelayCommand] Task SaveSettings() => Try(async () =>
    {
        await _gate.SaveSettings(Token, null);
        await _gate.SaveSecurity(TimeoutMinutes, LockAfterChange);
        await _gate.Sync();
    });

    /// <summary>
    /// Opens start.gg's own login page in a native web view and watches its cookies; once start.gg confirms
    /// they are a signed-in session they are stored and the window closes.
    /// </summary>
    [RelayCommand] void SignIn()
    {
        var dialog = new NativeWebDialog { Title = "Sign in to start.gg", Source = new Uri("https://www.start.gg/login") };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        string last = ""; bool busy = false, clear = _signedOut;
        timer.Tick += async (_, _) =>
        {
            if (busy || dialog.TryGetCookieManager() is not { } jar) return;
            busy = true;
            await Try(async () =>
            {
                var cookies = (await jar.GetCookiesAsync()).Where(c => c.Domain.EndsWith("start.gg")).ToList();
                if (clear) { cookies.ForEach(jar.DeleteCookie); clear = _signedOut = false; dialog.Refresh(); return; }
                var header = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
                if (header == last || await _gate.SignIn(last = header) == null) return;
                dialog.Close();
                await _gate.Sync();
            });
            busy = false;
        };
        dialog.Closing += (_, _) => timer.Stop();
        timer.Start();
        dialog.Show();
    }

    /// <summary>Forgets the session; the next sign-in also clears it from the web view so another account can be used.</summary>
    [RelayCommand] Task SignOut() => Try(async () =>
    {
        _signedOut = true;
        await _gate.SaveSettings(null, "");
    });

    [RelayCommand] Task AddUser() => Try(async () =>
    {
        await _gate.SaveUser(NewName, NewPassword, NewAdmin);
        (NewName, NewPassword, NewAdmin) = ("", "", false);
    });

    [RelayCommand] Task DeleteUser(User u) => Try(() => _gate.DeleteUser(u.Id));

    [RelayCommand] Task Pay() => Take(false);
    [RelayCommand] Task PayAndCheckIn() => Take(true);

    async Task Take(bool checkIn)
    {
        if (!decimal.TryParse(PayAmount, out var amount)) { Message = "Enter a payment amount"; return; }
        await Edit(p =>
        {
            p.Pay(amount, PayMethod, PayNote, User!.Name);
            if (checkIn) p.SetCheckIn(true);
        });
        (PayAmount, PayNote) = (Math.Max(Selected?.Owed ?? 0, 0).ToString("0.00"), "");
    }

    [RelayCommand] void FillEvent(PlayerEvent e) => (PayAmount, PayNote) = (e.Fee.ToString("0.00"), e.Name);

    [RelayCommand] async Task SetOwed()
    {
        if (!decimal.TryParse(OwedInput, out var owed)) { Message = "Enter the amount owed"; return; }
        await Edit(p => p.SetOwed(owed));
        OwedInput = "";
    }

    [RelayCommand] Task ToggleCheckIn() => Edit(p => p.SetCheckIn(!p.IsCheckedIn));
    [RelayCommand] Task FollowRemote() => Edit(p => p.FollowRemote());
    [RelayCommand] Task KeepLocal() => Edit(p => p.KeepLocal());
    [RelayCommand] Task SaveNote() => Edit(p => p.Note = Note);
    [RelayCommand] Task VoidPayment(Payment pay) => Edit(p => p.Void(pay.Id));
}
