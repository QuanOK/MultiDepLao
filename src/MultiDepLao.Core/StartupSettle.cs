namespace MultiDepLao.Core;

/// <summary>Giai doan "dang mo" cua tai khoan PC: giu cua so Zalo ngoai man hinh cho den khi no het tu doi style/vi tri/hien.
/// Luat theo su kien (Phase 5 2b), do thuc te: da dang nhap Zalo doi style 2 cum (~5,6 s va ~7,2 s), QR doi 1 lan (~1,8 s).</summary>
public static class StartupSettle
{
    public enum Kind { Unknown, LoggedIn, Qr }

    /// <summary>Style cua lan Zalo tu doi style DAU TIEN co du cac bit nay -> da dang nhap.</summary>
    public const uint LoggedInStyleMask = 0x00050000;

    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(1500);
    /// <summary>Luat cu (chua phan loai): toi thieu 11 s ke tu luc gan.</summary>
    public static readonly TimeSpan Min = TimeSpan.FromSeconds(11);
    /// <summary>Da dang nhap, da thay lan doi style thu 2: chi can yen chung nay.</summary>
    public static readonly TimeSpan LoggedInQuiet = TimeSpan.FromMilliseconds(500);
    /// <summary>Da dang nhap, moi thay 1 lan doi style: phai YEN (ke tu thay doi cuoi) chung nay, phu cac cum cach 5/6/10 s.</summary>
    public static readonly TimeSpan LoggedInOneChangeWait = TimeSpan.FromMilliseconds(10500);
    public static readonly TimeSpan QrMin = TimeSpan.FromSeconds(3);
    /// <summary>Tran cung ke tu luc gan lan dau.</summary>
    public static readonly TimeSpan Max = TimeSpan.FromSeconds(20);
    /// <summary>Tran cung ke tu luc tao Slot (co ca khi chua gan duoc / dang thu nho).</summary>
    public static readonly TimeSpan MaxSinceSlot = TimeSpan.FromSeconds(25);

    public readonly record struct Result(bool Settled, Kind Kind, bool Capped, string Reason);

    public static Kind Classify(long firstStyle) =>
        (firstStyle & LoggedInStyleMask) == LoggedInStyleMask ? Kind.LoggedIn : Kind.Qr;

    public static string KindName(Kind k) => k switch { Kind.LoggedIn => "dang-nhap", Kind.Qr => "qr", _ => "chua-ro" };

    /// <param name="slotCreatedUtc">luc tao Slot.</param>
    /// <param name="startUtc">luc gan lan dau; default neu chua gan.</param>
    /// <param name="lastChangeUtc">lan cuoi Zalo tu doi style/tu hien/doi cua so.</param>
    /// <param name="styleChanges">so lan Zalo tu doi style tu luc gan.</param>
    /// <param name="firstStyle">style sau lan doi dau tien (bo qua neu styleChanges == 0).</param>
    public static Result Evaluate(DateTime slotCreatedUtc, DateTime startUtc, DateTime lastChangeUtc,
        int styleChanges, long firstStyle, DateTime nowUtc)
    {
        var kind = styleChanges > 0 ? Classify(firstStyle) : Kind.Unknown;
        bool attached = startUtc != default;
        if (attached && nowUtc - startUtc >= Max) return new(true, kind, true, "tran-20s");
        if (nowUtc - slotCreatedUtc >= MaxSinceSlot) return new(true, kind, true, "tran-25s-tu-slot");
        if (!attached) return new(false, kind, false, "chua-gan");
        var since = nowUtc - startUtc;
        var quiet = nowUtc - lastChangeUtc;
        switch (kind)
        {
            case Kind.LoggedIn:
                if (styleChanges >= 2) return quiet >= LoggedInQuiet ? new(true, kind, false, "doi-style-2-lan-yen") : new(false, kind, false, "cho-yen");
                return quiet >= LoggedInOneChangeWait ? new(true, kind, false, "doi-style-1-lan-yen-10s") : new(false, kind, false, "cho-lan-doi-2");
            case Kind.Qr:
                return since >= QrMin && quiet >= Quiet ? new(true, kind, false, "qr-yen") : new(false, kind, false, "cho-qr");
            default:
                return since >= Min && quiet >= Quiet ? new(true, kind, false, "chua-ro-11s-yen") : new(false, kind, false, "cho-chua-ro");
        }
    }
}
