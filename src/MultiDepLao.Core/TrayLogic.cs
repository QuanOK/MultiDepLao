namespace MultiDepLao.Core;

/// <summary>Quyet dinh thuan cua bieu tuong khay (khong Win32): cat tooltip, chon anh trong .ico.</summary>
public static class TrayLogic
{
    /// <summary>szTip toi da 127 ky tu (NOTIFYICONDATA v4 + NIF_SHOWTIP); giu gioi han 63 nhu ban WinForms cu.</summary>
    public const int MaxTip = 63;

    public static string ClampTip(string? text)
    {
        text ??= "";
        return text.Length > MaxTip ? text[..MaxTip] : text;
    }

    /// <summary>Chi gui NIM_MODIFY khi trang thai co/khong cham doi (tranh nhay icon).</summary>
    public static bool NeedsUpdate(bool shown, bool wanted) => shown != wanted;

    /// <summary>Hinh hoc cham do tren icon size x size: tam goc tren phai. Radius la ban kinh NGOAI (gom vien trang), ~ 28% canh;
    /// vien trang ~ 1/10 canh (toi thieu 1 px). Cham sat mep: Cx + Radius = size. Khi ve (stroke can giua nep) dung ban kinh Radius - Border/2.</summary>
    public static (double Cx, double Cy, double Radius, double Border) BadgeGeometry(int size)
    {
        double border = Math.Max(1, Math.Round(size / 10.0));
        double r = Math.Max(3, size * 0.28);
        double c = size - r;
        return (c, size - c, r, border);
    }

    /// <summary>Chon chi so anh trong .ico: nho nhat co canh &gt;= target; neu khong co thi lon nhat. -1 neu rong.</summary>
    public static int PickIconIndex(IReadOnlyList<int> sizes, int target)
    {
        int best = -1;
        for (int i = 0; i < sizes.Count; i++)
        {
            int s = sizes[i];
            if (best < 0) { best = i; continue; }
            int b = sizes[best];
            bool sOk = s >= target, bOk = b >= target;
            if (sOk && !bOk) best = i;
            else if (sOk && bOk && s < b) best = i;
            else if (!sOk && !bOk && s > b) best = i;
        }
        return best;
    }
}
