using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gatekeeper;

public record Remote(long Id, string Tag, string Prefix, string Name, bool CheckedIn, decimal? Balance, List<PlayerEvent> Events);
public record RemoteTournament(long Id, string Name, string Slug, DateTimeOffset? Date, List<Remote> Players, string Warning);

/// <summary>
/// Reads a tournament's participants. Names, events and check-in come from the public API when a developer
/// token is set; fees, balances and paid flags only exist on the site's internal API, where the balance
/// and paid fields additionally need a tournament admin's session cookie.
/// </summary>
public class StartGg(HttpClient http)
{
    const string Public = "https://api.start.gg/gql/alpha", Internal = "https://www.start.gg/api/-/gql";
    const string Base = "id gamerTag prefix checkedIn user{name} events{id name}";
    const string Money = "id balance events{id entryFee} eventsInfo{id paid}";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly Regex SlugRx = new(@"tournament/([^/?#\s]+)");

    record Resp(Data? Data, List<Err>? Errors, string? Message);
    record Err(string Message);
    record Data(Tournament? Tournament, Me? CurrentUser);
    record Me(string? Name, Tagged? Player);
    record Tagged(string? GamerTag);
    record Tournament(long Id, string Name, string Slug, long? StartAt, Participants? Participants);
    record Participants(PageInfo PageInfo, List<Node>? Nodes);
    record PageInfo(int TotalPages);
    record Node(long Id, string? GamerTag, string? Prefix, bool? CheckedIn, decimal? Balance, Named? User, List<Event>? Events, List<Info>? EventsInfo);
    record Named(string? Name);
    record Event(long Id, string? Name, decimal? EntryFee);
    record Info(string Id, bool? Paid); // Id is "<participantId>_<eventId>"

    /// <summary>Accepts a tournament URL, a bare slug, or a short link (Start.GG/xyz), which only the site's redirect can resolve.</summary>
    public async Task<string> ResolveSlug(string link)
    {
        var m = SlugRx.Match(link);
        if (m.Success) return m.Value;
        var seg = link.Trim().TrimEnd('/').Split('/')[^1];
        using var res = await http.GetAsync("https://www.start.gg/" + Uri.EscapeDataString(seg), HttpCompletionOption.ResponseHeadersRead);
        m = SlugRx.Match(res.RequestMessage!.RequestUri!.AbsolutePath);
        return m.Success ? m.Value : "tournament/" + seg;
    }

    public async Task<RemoteTournament> Fetch(string slug, string token, string cookie)
    {
        // The internal API is always asked (it has the fees even without a cookie); with a token the public API runs alongside it
        var site = All(Internal, slug, Base + " " + Money, 500, "Cookie", cookie);
        var t = token == "" ? await site : await All(Public, slug, Base, 100, "Authorization", "Bearer " + token);
        var warning = cookie == "" ? "No Start.GG session cookie set: amounts owed aren't being pulled" : "";
        var money = new Dictionary<long, Node>();
        try
        {
            money = (await site).Participants!.Nodes!.ToDictionary(n => n.Id);
            if (cookie != "" && money.Values.All(n => n.Balance == null))
                warning = "Start.GG returned no balances: the session cookie has expired or isn't a tournament admin's";
        }
        catch (Exception e) { warning = "Fees and balances not updated: " + e.Message; }

        return new(t.Id, t.Name, t.Slug, t.StartAt is { } at ? DateTimeOffset.FromUnixTimeSeconds(at) : null, t.Participants!.Nodes!.Select(n =>
        {
            var m = money.GetValueOrDefault(n.Id);
            var fees = (m?.Events ?? []).ToDictionary(e => e.Id, e => e.EntryFee ?? 0);
            var paid = (m?.EventsInfo ?? []).ToDictionary(i => long.Parse(i.Id.Split('_')[^1]), i => i.Paid);
            return new Remote(n.Id, n.GamerTag ?? "", n.Prefix ?? "", n.User?.Name ?? "", n.CheckedIn ?? false, m?.Balance,
                (n.Events ?? []).Select(e => new PlayerEvent(e.Id, e.Name ?? "", fees.GetValueOrDefault(e.Id), paid.GetValueOrDefault(e.Id))).ToList());
        }).ToList(), warning);
    }

    /// <summary>Every page of the tournament's participants, merged into the first page's response.</summary>
    async Task<Tournament> All(string url, string slug, string fields, int perPage, string header, string auth)
    {
        var query = $"query($slug:String,$page:Int){{tournament(slug:$slug){{id name slug startAt participants(isAdmin:true,query:{{page:$page,perPage:{perPage}}}){{pageInfo{{totalPages}} nodes{{{fields}}}}}}}}}";
        Tournament? all = null;
        for (var page = 1; all == null || page <= all.Participants!.PageInfo.TotalPages; page++)
        {
            var t = (await Post(url, new { query, variables = new { slug, page } }, header, auth)).Tournament
                ?? throw new Exception("Tournament not found on Start.GG");
            t = t with { Participants = new(t.Participants?.PageInfo ?? new(0), t.Participants?.Nodes ?? []) };
            if (all == null) all = t; else all.Participants!.Nodes!.AddRange(t.Participants!.Nodes!);
        }
        return all;
    }

    /// <summary>The account a site session cookie is signed in to, or null if it isn't signed in.</summary>
    public async Task<string?> WhoAmI(string cookie) =>
        (await Post(Internal, new { query = "{currentUser{name player{gamerTag}}}" }, "Cookie", cookie)).CurrentUser is { } me
            ? me.Player?.GamerTag ?? me.Name ?? "Start.GG user" : null;

    async Task<Data> Post(string url, object body, string header, string auth)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("client-version", "20");
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 Gatekeeper");
        if (auth != "") req.Headers.TryAddWithoutValidation(header, auth);
        using var res = await http.SendAsync(req);
        Resp? r = null;
        try { r = JsonSerializer.Deserialize<Resp>(await res.Content.ReadAsStringAsync(), Json); } catch (JsonException) { }
        return r?.Data ?? throw new Exception(r?.Errors?.FirstOrDefault()?.Message ?? r?.Message ?? $"Start.GG returned HTTP {(int)res.StatusCode}");
    }
}
