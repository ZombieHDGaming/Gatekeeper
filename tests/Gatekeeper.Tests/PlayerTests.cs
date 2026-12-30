using Gatekeeper;

public class PlayerTests
{
    static Remote Remote(decimal? balance, bool checkedIn = false) => new(1, "Tag", "", "", checkedIn, balance, []);

    static Player Synced(decimal? balance)
    {
        var p = new Player { Id = 1 };
        p.Merge(Remote(balance));
        return p;
    }

    [Fact]
    public void Follows_startgg_until_edited()
    {
        var p = Synced(20);
        p.Merge(Remote(15));
        Assert.Equal(15, p.Owed);
        Assert.False(p.HasLocal);
    }

    [Fact]
    public void Payment_survives_sync_and_flags_a_later_startgg_change()
    {
        var p = Synced(20);
        p.Pay(5, "Cash", "", "staff");
        p.Merge(Remote(20));
        Assert.Equal(15, p.Owed);
        Assert.False(p.OwedConflict);

        p.Merge(Remote(10));
        Assert.Equal(15, p.Owed);
        Assert.True(p.OwedConflict);

        p.Pay(2, "Cash", "", "staff"); // another edit must not hide the conflict
        Assert.True(p.OwedConflict);
        p.KeepLocal();
        Assert.False(p.OwedConflict);
        Assert.Equal(13, p.Owed);
    }

    [Fact]
    public void Local_value_is_dropped_once_startgg_agrees()
    {
        var p = Synced(20);
        p.Pay(20, "Card", "", "staff");
        p.SetCheckIn(true);
        p.Merge(Remote(0, checkedIn: true));
        Assert.False(p.HasLocal);
        Assert.Equal(0, p.Owed);
        Assert.True(p.IsCheckedIn);
        Assert.Single(p.Payments);
    }

    [Fact]
    public void Void_restores_the_amount_and_follow_remote_discards_edits()
    {
        var p = Synced(20);
        p.Pay(20, "Cash", "", "staff");
        p.Payments[0].Id = 7;
        p.Void(7);
        Assert.Equal(20, p.Owed);
        Assert.False(p.HasLocal);

        p.SetOwed(5);
        p.SetCheckIn(true);
        p.FollowRemote();
        Assert.Equal(20, p.Owed);
        Assert.False(p.IsCheckedIn);
    }

    [Fact]
    public void Unknown_balance_keeps_the_last_known_one()
    {
        var p = Synced(20);
        p.Merge(Remote(null)); // cookie expired
        Assert.Equal(20, p.Owed);
    }

    [Fact]
    public void Summary_totals_desk_payments_and_what_is_still_owed()
    {
        var paid = Synced(10); paid.Pay(10, "Cash", "", "a");
        var part = Synced(25); part.Pay(5, "Card", "", "a"); part.SetCheckIn(true);
        var s = Summary.Of(1, "T", null, [paid, part, Synced(null)]);
        Assert.Equal((3, 1, 15m, 2, 20m, 1), (s.Players, s.CheckedIn, s.Collected, s.Payments, s.Outstanding, s.Owing));
    }
}
