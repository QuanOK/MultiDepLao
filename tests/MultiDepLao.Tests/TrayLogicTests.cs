using MultiDepLao.Core;
using Xunit;

namespace MultiDepLao.Tests;

public class TrayLogicTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void NeedsUpdate_OnlyOnChange(bool shown, bool wanted, bool expected)
        => Assert.Equal(expected, TrayLogic.NeedsUpdate(shown, wanted));

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    public void BadgeGeometry_StaysInsideTopRight(int size)
    {
        var g = TrayLogic.BadgeGeometry(size);
        Assert.True(g.Cx > size / 2.0);
        Assert.True(g.Cy < size / 2.0);
        // Radius = ban kinh ngoai (da gom vien) -> cham nam tron trong khung
        Assert.True(g.Cx + g.Radius <= size + 0.001);
        Assert.True(g.Cy - g.Radius >= -0.001);
        Assert.True(g.Radius > g.Border);   // con ban kinh ve (Radius - Border/2) duong
        Assert.True(g.Border >= 1);
    }

    [Fact]
    public void ClampTip_cat_o_63()
    {
        Assert.Equal(63, TrayLogic.ClampTip(new string('a', 100)).Length);
        Assert.Equal("abc", TrayLogic.ClampTip("abc"));
        Assert.Equal("", TrayLogic.ClampTip(null));
    }

    [Theory]
    [InlineData(16, 0)]
    [InlineData(20, 1)]   // 24 la nho nhat >= 20 (index 1 trong {16,24,32,256})? xem mang ben duoi
    [InlineData(32, 2)]
    [InlineData(40, 3)]
    [InlineData(300, 3)]
    public void PickIconIndex_nho_nhat_khong_nho_hon_dich(int target, int expected)
    {
        Assert.Equal(expected, TrayLogic.PickIconIndex(new[] { 16, 24, 32, 256 }, target));
    }

    [Fact]
    public void PickIconIndex_rong_va_chi_co_anh_nho()
    {
        Assert.Equal(-1, TrayLogic.PickIconIndex(Array.Empty<int>(), 16));
        Assert.Equal(1, TrayLogic.PickIconIndex(new[] { 16, 24 }, 48));
    }
}
