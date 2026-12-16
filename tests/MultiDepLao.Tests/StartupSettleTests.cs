using MultiDepLao.Core;

namespace MultiDepLao.Tests;

public class StartupSettleTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const long LoggedIn = 0x16CF0000, Qr = 0x14000000;

    // slot tao luc T0-0,2 s, gan luc T0.
    private static StartupSettle.Result E(double lastChange, int changes, long style, double now, bool attached = true) =>
        StartupSettle.Evaluate(T0.AddSeconds(-0.2), attached ? T0 : default, T0.AddSeconds(lastChange), changes, style, T0.AddSeconds(now));

    [Fact] public void Classify_ByStyleMask()
    {
        Assert.Equal(StartupSettle.Kind.LoggedIn, StartupSettle.Classify(LoggedIn));
        Assert.Equal(StartupSettle.Kind.Qr, StartupSettle.Classify(Qr));
        Assert.Equal(StartupSettle.Kind.Qr, StartupSettle.Classify(0x00040000));
    }

    // Luat 2: da dang nhap
    [Fact] public void LoggedIn_TwoChanges_QuietBoundary()
    {
        Assert.False(E(7.2, 2, LoggedIn, 7.6).Settled);
        Assert.True(E(7.2, 2, LoggedIn, 7.7).Settled);
        Assert.Equal(StartupSettle.Kind.LoggedIn, E(7.2, 2, LoggedIn, 7.7).Kind);
    }
    [Fact] public void LoggedIn_GapBetweenChanges_5_6_10()
    {
        foreach (var gap in new[] { 5.0, 6.0, 10.0 })
        {
            double first = 5.6, second = first + gap;
            // moi thay 1 lan: phai YEN >= 10,5 s tu lan doi cuoi => khong on dinh truoc khi lan doi 2 den (gap <= 10 s)
            Assert.False(E(first, 1, LoggedIn, second - 0.01).Settled);
            Assert.False(E(first, 1, LoggedIn, first + 10.4).Settled);
            Assert.False(E(second, 2, LoggedIn, second + 0.4).Settled);
            Assert.True(E(second, 2, LoggedIn, second + 0.5).Settled);
        }
    }
    [Fact] public void LoggedIn_OneChange_NeedsQuietTenAndHalfSinceLastChange()
    {
        Assert.False(E(5.6, 1, LoggedIn, 10.5).Settled);    // da 10,5 s ke tu luc gan nhung moi yen 4,9 s
        Assert.False(E(5.6, 1, LoggedIn, 16.0).Settled);    // yen 10,4 s
        Assert.True(E(5.6, 1, LoggedIn, 16.1).Settled);     // yen 10,5 s (< tran 20 s)
        Assert.False(E(10.2, 1, LoggedIn, 16.1).Settled);   // thay doi moi hon -> phai yen lai tu dau
        Assert.Equal("cho-lan-doi-2", E(5.6, 1, LoggedIn, 10.5).Reason);
    }
    [Fact] public void LoggedIn_OneChange_StillCappedAt20s()
    {
        var r = E(15.0, 1, LoggedIn, 20.0);
        Assert.True(r.Settled); Assert.True(r.Capped);
    }
    [Fact] public void Unknown_OldRule()
    {
        Assert.False(E(0, 0, 0, 10.9).Settled);
        Assert.False(E(10.0, 0, 0, 11.0).Settled);
        Assert.True(E(9.5, 0, 0, 11.0).Settled);
        Assert.Equal(StartupSettle.Kind.Unknown, E(0, 0, 0, 11).Kind);
    }
    // Luat 3: QR
    [Fact] public void Qr_QuietAndThreeSeconds()
    {
        Assert.False(E(1.8, 1, Qr, 2.9).Settled);   // yen 1,1 s va chua toi 3 s
        Assert.False(E(1.8, 1, Qr, 3.2).Settled);   // toi 3 s nhung yen moi 1,4 s
        Assert.True(E(1.5, 1, Qr, 3.0).Settled);   // dung bien: yen 1,5 s va 3 s
        Assert.True(E(1.0, 1, Qr, 3.0).Settled);
        Assert.False(E(2.0, 1, Qr, 3.4).Settled);
    }
    // Luat 4: tran
    [Fact] public void Cap20s_FromStart_EvenIfChanging()
    {
        Assert.False(E(19.9, 2, LoggedIn, 19.99).Settled);
        var r = E(19.95, 2, LoggedIn, 20);
        Assert.True(r.Settled); Assert.True(r.Capped);
    }
    [Fact] public void Cap25s_FromSlot_WhenNotAttached()
    {
        Assert.False(E(0, 0, 0, 24.7, attached: false).Settled);   // slot tao luc -0,2 s
        var r = E(0, 0, 0, 25.2, attached: false);
        Assert.True(r.Settled); Assert.True(r.Capped);
    }
    [Fact] public void NotAttached_NeverSettlesBeforeCap()
    {
        Assert.False(E(100, 0, 0, 10, attached: false).Settled);
        Assert.Equal("chua-gan", E(100, 0, 0, 10, attached: false).Reason);
    }
}
