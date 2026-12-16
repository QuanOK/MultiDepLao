namespace MultiDepLao.Core;

/// <summary>Hinh chu nhat theo pixel thiet bi, toa do man hinh ao (co the am).</summary>
public readonly record struct PxRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public long Area => Width <= 0 || Height <= 0 ? 0 : (long)Width * Height;

    public static PxRect FromSize(int left, int top, int width, int height) => new(left, top, left + width, top + height);

    public long IntersectArea(PxRect o)
    {
        long w = Math.Min(Right, o.Right) - Math.Max(Left, o.Left);
        long h = Math.Min(Bottom, o.Bottom) - Math.Max(Top, o.Top);
        return w <= 0 || h <= 0 ? 0 : w * h;
    }
}

/// <summary>Mot man hinh: Bounds = toan man hinh, Work = vung lam viec (tru taskbar), Dpi = DPI hieu dung (96 = 100 %).</summary>
public sealed record ScreenInfo(PxRect Bounds, PxRect Work, int Dpi = 96);

/// <summary>
/// Vi tri cua so da luu trong cau hinh. DON VI: PIXEL THIET BI (khong phai DIP) o toa do man hinh ao, vi DIP phu thuoc DPI
/// cua man hinh dang chua cua so (khac nhau giua cac man hinh) con pixel thi khong mo ho; Dpi = DPI man hinh luc luu
/// (de co gian kich thuoc neu DPI man hinh do da doi). Left/Top/Width/Height la vung BINH THUONG (restore bounds),
/// Maximized la trang thai phong to. null/thieu = chua tung luu.
/// </summary>
public sealed class WindowConfig
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    public int Dpi { get; set; } = 96;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Width >= 100 && Height >= 100 && Width <= 20000 && Height <= 20000
        && Math.Abs((long)Left) < 1_000_000 && Math.Abs((long)Top) < 1_000_000
        && Dpi >= 48 && Dpi <= 480;
}

public static class WindowPlacementLogic
{
    public const double MinVisibleFraction = 0.30;
    /// <summary>Chieu cao thanh tieu de can nhin thay (pixel) va chieu rong toi thieu cua no tren mot vung lam viec.</summary>
    public const int TitleBarPx = 32, TitleBarMinVisiblePx = 100;

    /// <summary>
    /// Tinh vung binh thuong sau khi dua vao man hinh hien co. Khong doi neu da nhin thay du (>= 30 % dien tich tren cac
    /// vung lam viec va thanh tieu de nhin thay duoc); neu khong: chon man hinh co giao nhieu nhat (khong giao thi gan nhat),
    /// thu lai neu lon hon vung lam viec, roi keo vao trong. Kich thuoc co gian theo ti le DPI man hinh dich / DPI luc luu.
    /// </summary>
    public static PxRect Resolve(PxRect saved, int savedDpi, IReadOnlyList<ScreenInfo> screens)
    {
        if (screens.Count == 0) return saved;
        var target = PickScreen(saved, screens);
        int w = saved.Width, h = saved.Height;
        if (savedDpi > 0 && target.Dpi > 0 && savedDpi != target.Dpi)
        {
            w = (int)Math.Round(w * (double)target.Dpi / savedDpi);
            h = (int)Math.Round(h * (double)target.Dpi / savedDpi);
        }
        w = Math.Min(w, target.Work.Width);
        h = Math.Min(h, target.Work.Height);
        var r = PxRect.FromSize(saved.Left, saved.Top, w, h);
        bool sizeChanged = w != saved.Width || h != saved.Height;
        if (!sizeChanged && IsAcceptablyVisible(r, screens)) return r;
        return Clamp(r, target.Work);
    }

    public static bool IsAcceptablyVisible(PxRect r, IReadOnlyList<ScreenInfo> screens)
    {
        if (r.Area == 0) return false;
        long visible = 0;
        foreach (var s in screens) visible += r.IntersectArea(s.Work);
        if (visible < r.Area * MinVisibleFraction) return false;
        foreach (var s in screens)
        {
            long w = Math.Min(r.Right, s.Work.Right) - Math.Max(r.Left, s.Work.Left);
            bool rowOk = r.Top >= s.Work.Top && r.Top < s.Work.Bottom - TitleBarPx / 2;
            if (rowOk && w >= TitleBarMinVisiblePx) return true;
        }
        return false;
    }

    public static ScreenInfo PickScreen(PxRect r, IReadOnlyList<ScreenInfo> screens)
    {
        ScreenInfo best = screens[0];
        long bestArea = -1;
        foreach (var s in screens)
        {
            long a = r.IntersectArea(s.Bounds);
            if (a > bestArea) { bestArea = a; best = s; }
        }
        if (bestArea > 0) return best;
        // khong giao man hinh nao: chon man hinh gan tam cua so nhat (khoang cach toi hinh chu nhat man hinh)
        double cx = (r.Left + r.Right) / 2.0, cy = (r.Top + r.Bottom) / 2.0, bestD = double.MaxValue;
        foreach (var s in screens)
        {
            double dx = Math.Max(Math.Max(s.Bounds.Left - cx, 0), cx - s.Bounds.Right);
            double dy = Math.Max(Math.Max(s.Bounds.Top - cy, 0), cy - s.Bounds.Bottom);
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = s; }
        }
        return best;
    }

    /// <summary>Keo r vao trong work (thu lai neu lon hon).</summary>
    public static PxRect Clamp(PxRect r, PxRect work)
    {
        int w = Math.Min(r.Width, work.Width), h = Math.Min(r.Height, work.Height);
        int l = Math.Clamp(r.Left, work.Left, work.Right - w);
        int t = Math.Clamp(r.Top, work.Top, work.Bottom - h);
        return PxRect.FromSize(l, t, w, h);
    }
}
