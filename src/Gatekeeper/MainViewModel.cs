using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Velopack;
using Velopack.Sources;

namespace Gatekeeper;

public partial class MainViewModel : ObservableObject
{
    readonly Gate _gate;
    long? _selectedId;   // survives the list being replaced on refresh
    bool _confirmReplace, _signedOut;
    DateTime _lastActivity = DateTime.UtcNow;
    readonly UpdateManager _updates = new(new GithubSource("https://github.com/ZombieHDGaming/Gatekeeper", null, false));
    UpdateInfo? _update;
    [ObservableProperty] string _updateText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoggedIn), nameof(IsAdmin))] User? _user;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players), nameof(Status), nameof(Warning), nameof(Stats), nameof(SignedIn), nameof(Account))] State? _state;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players))] string _search = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players))] string _filter = "All";
    [ObservableProperty] Player? _selected;
    [ObservableProperty] bool _needsSetup, _newAdmin, _lockAfterChange;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDesk))] bool _showSettings, _showArchive;
    [ObservableProperty] List<Row> _archive = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReportStats), nameof(ReportTitle))] Report? _report;
    int[] _reportIds = [];
    int? _confirmRemove;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TimeoutText))] int _timeoutSeconds = 60;
    [ObservableProperty] string _setupName = "";
    [ObservableProperty] string _pin = "", _message = "";
    [ObservableProperty] string _payAmount = "", _payMethod = "Cash", _payNote = "", _owedInput = "", _note = "";
    [ObservableProperty] string _link = "", _token = "", _newName = "", _newPassword = "";
    [ObservableProperty] List<User> _users = [];

    public MainViewModel(Gate gate)
    {
        _gate = gate;
        gate.Changed += () => Dispatcher.UIThread.Post(() => _ = Refresh());
        _ = Lock();
        // Looks for a newer release now and every hour; only an installed copy can update itself
        if (_updates.IsInstalled) DispatcherTimer.Run(() => { _ = FindUpdate(); return true; }, TimeSpan.FromHours(1), DispatcherPriority.Background);
        _ = FindUpdate();
        // Idle check: anything the user does in the window calls Touch()
        DispatcherTimer.Run(() =>
        {
            if (LoggedIn && DateTime.UtcNow - _lastActivity > TimeSpan.FromSeconds(State?.TimeoutSeconds ?? 60)) _ = Lock();
            return true;
        }, TimeSpan.FromSeconds(1));
    }

    /// <summary>Downloads a newer release in the background; it is only installed when the button is pressed.</summary>
    async Task FindUpdate()
    {
        try
        {
            if (!_updates.IsInstalled || await _updates.CheckForUpdatesAsync() is not { } update) return;
            await _updates.DownloadUpdatesAsync(update);
            (_update, UpdateText) = (update, $"Restart to update to {update.TargetFullRelease.Version}");
        }
        catch { /* offline, or no release yet: try again next time */ }
    }

    [RelayCommand] void Update() => _updates.ApplyUpdatesAndRestart(_update);

    public void Touch() => _lastActivity = DateTime.UtcNow;
    public string[] Keys { get; } = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "Clear", "0", "⌫"];
    public string TimeoutText => $"Signs out after {TimeoutSeconds} seconds without activity.";

    /// <summary>Back to the sign-in screen.</summary>
    [RelayCommand] Task Lock() => Try(async () =>
    {
        (User, State, ShowSettings, ShowArchive, Token, Pin) = (null, null, false, false, "", "");
        (NeedsSetup, TimeoutSeconds) = await _gate.LoginInfo();
    });

    [RelayCommand] void Key(string key) => Pin = key switch { "Clear" => "", "⌫" => Pin.Length > 0 ? Pin[..^1] : "", _ => Pin.Length < 8 ? Pin + key : Pin };

    public bool LoggedIn => User != null;
    public bool IsAdmin => User?.IsAdmin == true;
    public bool SignedIn => State is { Account: not "" };
    public string Account => SignedIn ? $"Start.GG: signed in as {State!.Account}" : "Start.GG: not signed in, so amounts owed aren't syncing";
    public string[] Methods { get; } = ["Cash", "Card", "Venmo", "PayPal", "Zelle", "Other"];
    public string[] Filters { get; } = ["All", "Owing", "Not arrived", "Needs review", "Removed"];
    public string WebUrl { get; } = $"Browser UI for other devices on this network: http://{Dns.GetHostName()}:5080";

    public List<Player> Players => (State?.Players ?? []).Where(p => Filter switch
        {
            "Owing" => p.Owes && !p.Removed,
            "Not arrived" => !p.IsCheckedIn && !p.Removed,
            "Removed" => p.Removed,
            "Needs review" => p.NeedsReview,
            _ => true,
        } && (p.Tag + " " + p.Prefix + " " + p.Name).Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    public string Status => State is not { Slug: not "" } s ? "No tournament imported" : $"{s.Name}  ·  synced {s.LastSync?.ToLocalTime():T}";
    public string Warning => State?.Error ?? "";

    public record Stat(string Label, string Value, string Sub, bool Owes = false, bool PaidUp = false);

    public Stat[] Stats => State?.Players is not { } all ? [] : Summary.Of(0, "", null, all) is var s ?
    [
        new("PLAYERS", s.Players.ToString(), "registered"),
        new("CHECKED IN", s.CheckedIn.ToString(), $"{s.Players - s.CheckedIn} still to arrive"),
        new("OUTSTANDING", s.Outstanding.ToString("$0.00"), $"{s.Owing} players owe", Owes: s.Owes),
        new("COLLECTED", s.Collected.ToString("$0.00"), $"{s.Payments} payments", PaidUp: true),
    ] : [];

    /// <summary>A tournament in the archive list, with its tick box.</summary>
    public partial class Row(Summary summary, bool canRemove) : ObservableObject
    {
        public Summary Summary => summary;
        public bool CanRemove => canRemove;
        [ObservableProperty] bool _picked;
    }

    public bool ShowDesk => !ShowSettings && !ShowArchive;
    public string ReportTitle => Report is not { Tournaments: { Count: > 0 } t } ? "" : t.Count == 1 ? t[0].Name : $"{t.Count} tournaments";
    public Stat[] ReportStats => Report?.Tournaments is not { } t ? [] :
    [
        new("PLAYERS", t.Sum(x => x.Players).ToString(), $"{t.Sum(x => x.CheckedIn)} checked in"),
        new("COLLECTED", t.Sum(x => x.Collected).ToString("$0.00"), $"{t.Sum(x => x.Payments)} payments", PaidUp: true),
        new("OUTSTANDING", t.Sum(x => x.Outstanding).ToString("$0.00"), $"{t.Sum(x => x.Owing)} players owe", Owes: t.Any(x => x.Owes)),
        new("PAID ON START.GG", t.Sum(x => x.PaidOnline).ToString("$0.00"), "entry fees not taken at the desk"),
    ];

    partial void OnShowSettingsChanged(bool value) { if (value) ShowArchive = false; }
    partial void OnShowArchiveChanged(bool value)
    {
        if (!value) return;
        (ShowSettings, Report) = (false, null);
        _ = Try(async () => Archive = (await _gate.Report()).Tournaments.Select(s => new Row(s, IsAdmin && !s.Current)).ToList());
    }

    /// <summary>The row whose button was pressed, or every ticked row for the buttons above the list.</summary>
    int[] Ids(Row? row) => row != null ? [row.Summary.Id]
        : Archive.Where(r => r.Picked).Select(r => r.Summary.Id).ToArray() is { Length: > 0 } ids ? ids : throw new Exception("Tick at least one tournament first");

    [RelayCommand] Task OpenReport(Row? row) => Try(async () => Report = await _gate.Report(_reportIds = Ids(row)));
    [RelayCommand] void CloseReport() => Report = null;
    [RelayCommand] Task Export(Row? row) => Try(() => SaveCsv("gatekeeper-players.csv", Ids(row), false));
    [RelayCommand] Task ExportReport() => Try(() => SaveCsv("gatekeeper-report.csv", _reportIds, true));

    async Task SaveCsv(string name, int[] ids, bool report)
    {
        var window = ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).MainWindow!;
        if (await window.StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = name, DefaultExtension = "csv" }) is not { } file) return;
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(await _gate.Export(ids, report));
    }

    [RelayCommand] Task RemoveArchive(Row row) => Try(async () =>
    {
        if (_confirmRemove != row.Summary.Id)
        {
            _confirmRemove = row.Summary.Id;
            throw new Exception($"Removing {row.Summary.Name} deletes its players and payments from this computer. Press Remove again to confirm.");
        }
        await _gate.RemoveArchive(row.Summary.Id);
        Archive = Archive.Where(r => r != row).ToList();
    });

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
        try { User = await _gate.Login(Pin, SetupName) ?? throw new Exception("Wrong PIN"); }
        finally { Pin = ""; }
        SetupName = "";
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
            throw new Exception("A tournament is already loaded. Importing a different one moves the current one to the archive. Press Import again to confirm.");
        }
        _confirmReplace = false;
        await _gate.Sync(Link);
        Link = "";
    });

    [RelayCommand] Task SaveSettings() => Try(async () =>
    {
        await _gate.SaveSettings(Token, null);
        await _gate.SaveSecurity(TimeoutSeconds, LockAfterChange);
        await _gate.Sync();
    });

    /// <summary>
    /// Opens Start.GG's own login page in a native web view and watches its cookies; once Start.GG confirms
    /// they are a signed-in session they are stored and the window closes.
    /// </summary>
    [RelayCommand] void SignIn()
    {
        var dialog = new NativeWebDialog { Title = "Sign in to Start.GG", Source = new Uri("https://www.start.gg/login") };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        string last = ""; bool busy = false, clear = _signedOut;
        // The dialog starts the system web view from an async void, so a failure there (no WebView2 or WebKitGTK,
        // say) can't be caught around Show(): unhandled, it would take the whole app down
        DispatcherUnhandledExceptionEventHandler? failed = null;
        void Stop() { timer.Stop(); Dispatcher.UIThread.UnhandledException -= failed; }
        Dispatcher.UIThread.UnhandledException += failed = (_, e) =>
        {
            Stop();
            (Message, e.Handled) = ("The Start.GG sign-in window couldn't open: " + e.Exception.Message.Split('\n')[0].Split(". ")[0], true);
        };
        timer.Tick += async (_, _) =>
        {
            Touch(); // signing in on Start.GG must not trip the idle sign-out
            if (busy) return;
            busy = true;
            await Try(async () =>
            {
                if (dialog.TryGetCookieManager() is not { } jar) return;
                var cookies = (await jar.GetCookiesAsync()).Where(c => c.Domain.EndsWith("start.gg")).ToList();
                if (clear) { cookies.ForEach(jar.DeleteCookie); clear = _signedOut = false; dialog.Refresh(); return; }
                var header = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
                if (header == last || await _gate.SignIn(last = header) == null) return;
                dialog.Close();
                await _gate.Sync();
            });
            busy = false;
        };
        dialog.Closing += (_, _) => Stop();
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
