using MultiDepLao.Core;
using Xunit;

namespace MultiDepLao.Tests;

public class WindowPlacementLogicTests
{
    // 1 man 1920x1080, taskbar day (work cao 1040)
    private static readonly ScreenInfo Main = new(new PxRect(0, 0, 1920, 1080), new PxRect(0, 0, 1920, 1040), 96);
    // man phu ben trai (toa do am)
    private static readonly ScreenInfo Left = new(new PxRect(-1920, 0, 0, 1080), new PxRect(-1920, 0, 0, 1080), 96);
    // man 150 % ben phai
    private static readonly ScreenInfo Right150 = new(new PxRect(1920, 0, 3840, 1080), new PxRect(1920, 0, 3840, 1080), 144);

    private static PxRect R(int l, int t, int w, int h) => PxRect.FromSize(l, t, w, h);

    [Fact]
    public void Visible_unchanged()
    {
        var r = WindowPlacementLogic.Resolve(R(100, 80, 1100, 852), 96, new[] { Main });
        Assert.Equal(R(100, 80, 1100, 852), r);
    }

    [Fact]
    public void NegativeCoordinates_kept_when_screen_exists()
    {
        var r = WindowPlacementLogic.Resolve(R(-1500, 100, 1100, 852), 96, new[] { Main, Left });
        Assert.Equal(R(-1500, 100, 1100, 852), r);
    }

    [Fact]
    public void SecondScreenUnplugged_pulled_to_main()
    {
        var r = WindowPlacementLogic.Resolve(R(-1500, 100, 1100, 852), 96, new[] { Main });
        Assert.Equal(R(0, 100, 1100, 852), r);
    }

    [Fact]
    public void FarOutsideX_minus3000_pulled_in()
    {
        var r = WindowPlacementLogic.Resolve(R(-3000, 50, 1100, 852), 96, new[] { Main });
        Assert.Equal(R(0, 50, 1100, 852), r);
    }

    [Fact]
    public void FarOutsideRightBottom_pulled_in()
    {
        var r = WindowPlacementLogic.Resolve(R(5000, 4000, 1100, 852), 96, new[] { Main });
        Assert.Equal(R(820, 188, 1100, 852), r);
    }

    [Fact]
    public void TooLarge_shrunk_to_work_area()
    {
        var r = WindowPlacementLogic.Resolve(R(0, 0, 2500, 1500), 96, new[] { Main });
        Assert.Equal(R(0, 0, 1920, 1040), r);
    }

    [Fact]
    public void WorkAreaWithTaskbar_not_overlapping_taskbar()
    {
        var topTaskbar = new ScreenInfo(new PxRect(0, 0, 1920, 1080), new PxRect(0, 48, 1920, 1080), 96);
        var r = WindowPlacementLogic.Resolve(R(100, 0, 1000, 800), 96, new[] { topTaskbar });
        Assert.Equal(R(100, 48, 1000, 800), r);   // thanh tieu de nam duoi taskbar tren -> keo xuong
    }

    [Fact]
    public void TitleBarAboveWorkArea_pulled_down()
    {
        var r = WindowPlacementLogic.Resolve(R(100, -200, 1000, 800), 96, new[] { Main });
        Assert.Equal(0, r.Top);
    }

    [Fact]
    public void LittleVisible_pulled_in_even_if_title_visible()
    {
        // chi con 10 % dien tich nhin thay (nhin thay goc trai tren)
        var r = WindowPlacementLogic.Resolve(R(1850, 1000, 1100, 852), 96, new[] { Main });
        Assert.True(WindowPlacementLogic.IsAcceptablyVisible(r, new[] { Main }));
        Assert.Equal(R(820, 188, 1100, 852), r);
    }

    [Fact]
    public void SpanningTwoScreens_ok_when_enough_visible()
    {
        var r = WindowPlacementLogic.Resolve(R(-500, 100, 1100, 852), 96, new[] { Main, Left });
        Assert.Equal(R(-500, 100, 1100, 852), r);
    }

    [Fact]
    public void SecondScreenOnlyWindow_with_second_screen_unplugged_when_in_gap()
    {
        // vung nam tren man phu 150 %, man phu bi rut -> ve man chinh, co gian theo DPI 96/144
        var r = WindowPlacementLogic.Resolve(R(2000, 100, 1650, 1200), 144, new[] { Main });
        Assert.Equal(1100, r.Width);
        Assert.Equal(800, r.Height);
        Assert.True(WindowPlacementLogic.IsAcceptablyVisible(r, new[] { Main }));
    }

    [Fact]
    public void Dpi150_screen_kept_size()
    {
        var r = WindowPlacementLogic.Resolve(R(2000, 20, 1650, 1000), 144, new[] { Main, Right150 });
        Assert.Equal(R(2000, 20, 1650, 1000), r);
    }

    [Fact]
    public void DpiChanged_scales_size()
    {
        // luu luc 100 % (1100x852), nay man do la 150 %
        var s150 = new ScreenInfo(new PxRect(0, 0, 3840, 2160), new PxRect(0, 0, 3840, 2100), 144);
        var r = WindowPlacementLogic.Resolve(R(100, 100, 1100, 852), 96, new[] { s150 });
        Assert.Equal(R(100, 100, 1650, 1278), r);
    }

    [Fact]
    public void NoScreens_returns_saved()
    {
        Assert.Equal(R(5, 5, 500, 500), WindowPlacementLogic.Resolve(R(5, 5, 500, 500), 96, Array.Empty<ScreenInfo>()));
    }

    [Fact]
    public void PickScreen_nearest_when_no_intersection()
    {
        var s = WindowPlacementLogic.PickScreen(R(-4000, 100, 500, 500), new[] { Main, Left });
        Assert.Equal(Left, s);
    }

    [Theory]
    [InlineData(47, false)]
    [InlineData(48, true)]
    [InlineData(480, true)]
    [InlineData(481, false)]
    [InlineData(0, false)]
    [InlineData(-96, false)]
    public void WindowConfig_Dpi_range(int dpi, bool valid)
        => Assert.Equal(valid, new WindowConfig { Width = 1100, Height = 800, Dpi = dpi }.IsValid);

    [Theory]
    [InlineData(99, 800, false)]
    [InlineData(100, 100, true)]
    [InlineData(20000, 20000, true)]
    [InlineData(20001, 800, false)]
    [InlineData(1000, 20001, false)]
    public void WindowConfig_size_range(int w, int h, bool valid)
        => Assert.Equal(valid, new WindowConfig { Width = w, Height = h }.IsValid);

    [Fact]
    public void Config_json_cu_va_Window_thieu_truong()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdl-wp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(dir);
            Directory.CreateDirectory(dir);
            var store = new ConfigStore(paths);
            // cau hinh cu: khong co truong window
            File.WriteAllText(paths.ConfigFile, "{\"sidebarCollapsed\":true}");
            Assert.Null(store.Load().Window);
            // window co mat nhung thieu truong: Dpi mac dinh 96, Left/Top 0
            File.WriteAllText(paths.ConfigFile, "{\"window\":{\"width\":1000,\"height\":700}}");
            var w = store.Load().Window!;
            Assert.Equal((0, 0, 1000, 700, false, 96), (w.Left, w.Top, w.Width, w.Height, w.Maximized, w.Dpi));
            Assert.True(w.IsValid);
            // window rong: khong hop le (khong nem)
            File.WriteAllText(paths.ConfigFile, "{\"window\":{}}");
            Assert.False(store.Load().Window!.IsValid);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void WindowConfig_validity_and_roundtrip_in_AppConfig()
    {
        Assert.False(new WindowConfig().IsValid);
        Assert.True(new WindowConfig { Width = 1100, Height = 852 }.IsValid);
        var dir = Path.Combine(Path.GetTempPath(), "mdl-wp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ConfigStore(new AppPaths(dir));
            var cfg = new AppConfig { Window = new WindowConfig { Left = -10, Top = 20, Width = 1000, Height = 800, Maximized = true, Dpi = 144 } };
            store.Save(cfg);
            var back = store.Load().Window!;
            Assert.Equal((-10, 20, 1000, 800, true, 144), (back.Left, back.Top, back.Width, back.Height, back.Maximized, back.Dpi));
            Assert.Null(new AppConfig().Window);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
