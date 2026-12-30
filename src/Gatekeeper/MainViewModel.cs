using System.Net;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Gatekeeper;

public partial class MainViewModel : ObservableObject
{
    readonly Gate _gate;
    long? _selectedId;   // survives the list being replaced on refresh
    bool _confirmReplace;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LoggedIn), nameof(IsAdmin))] User? _user;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players), nameof(Status), nameof(Summary))] State? _state;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players))] string _search = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Players))] bool _owingOnly;
    [ObservableProperty] Player? _selected;
    [ObservableProperty] bool _needsSetup, _showSettings, _newAdmin;
    [ObservableProperty] string _loginName = "", _loginPassword = "", _message = "";
    [ObservableProperty] string _payAmount = "", _payMethod = "Cash", _payNote = "", _owedInput = "", _note = "";
    [ObservableProperty] string _link = "", _token = "", _cookie = "", _newName = "", _newPassword = "";
    [ObservableProperty] List<User> _users = [];

    public MainViewModel(Gate gate)
    {
        _gate = gate;
        gate.Changed += () => Dispatcher.UIThread.Post(() => _ = Refresh());
        _ = Try(async () => NeedsSetup = await gate.NeedsSetup());
    }

    public bool LoggedIn => User != null;
    public bool IsAdmin => User?.IsAdmin == true;
    public string[] Methods { get; } = ["Cash", "Card", "Venmo", "PayPal", "Zelle", "Other"];
    public string WebUrl { get; } = $"Browser UI for other devices on this network: http://{Dns.GetHostName()}:5080";

    public List<Player> Players => (State?.Players ?? []).Where(p => (!OwingOnly || p.Owed > 0)
        && (p.Tag + " " + p.Prefix + " " + p.Name).Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    public string Status => State is not { Slug: not "" } s ? "No tournament imported"
        : $"{s.Name} · synced {s.LastSync?.ToLocalTime():T}" + (s.Error == "" ? "" : $" · ⚠ {s.Error}");

    public string Summary => State is not { } s ? "" : $"{s.Players.Count} players · {s.Players.Count(p => p.IsCheckedIn)} checked in · "
        + $"{s.Players.Count(p => p.Owed > 0)} owing {s.Players.Sum(p => Math.Max(p.Owed, 0)):0.00} · collected {s.Players.Sum(p => p.Payments.Sum(x => x.Amount)):0.00}";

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
        await Refresh();
    });

    [RelayCommand] Task Login() => Try(async () =>
    {
        User = await _gate.Login(LoginName, LoginPassword, allowSetup: true) ?? throw new Exception("Wrong name or password");
        (LoginPassword, NeedsSetup) = ("", false);
        if (IsAdmin && await _gate.Settings() is var c) (Token, Cookie) = (c.Token, c.Cookie);
        await Refresh();
    });

    [RelayCommand] void Logout() => (User, State, ShowSettings, Token, Cookie) = (null, null, false, "", "");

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
        await _gate.SaveSettings(Token, Cookie);
        await _gate.Sync();
    });

    [RelayCommand] Task AddUser() => Try(async () =>
    {
        await _gate.SaveUser(NewName, NewPassword, NewAdmin);
        (NewName, NewPassword, NewAdmin) = ("", "", false);
    });

    [RelayCommand] Task DeleteUser(User u) => Try(() => _gate.DeleteUser(u.Id));

    [RelayCommand] async Task Pay()
    {
        if (!decimal.TryParse(PayAmount, out var amount)) { Message = "Enter a payment amount"; return; }
        await Edit(p => p.Pay(amount, PayMethod, PayNote, User!.Name));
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
