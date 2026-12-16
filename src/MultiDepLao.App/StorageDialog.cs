using System.Windows;
using System.Windows.Controls;
using MultiDepLao.Core;

namespace MultiDepLao.App;

/// <summary>
/// Man hinh "Dung luong": tinh kich thuoc nen (chi doc, khong di vao reparse point) va cho don thu CUA app qua
/// <see cref="StorageCleanupPolicy"/> (allowlist). Moi lan don co hop xac nhan ghi ro muc + dung luong.
/// </summary>
public sealed class StorageDialog : Window
{
    private readonly Func<(StorageContext Ctx, IReadOnlyList<StorageAccount> Accounts)> _state;
    private readonly ILog _log;
    private readonly StackPanel _rows = new();
    private readonly StackPanel _clean = new();
    private readonly TextBlock _head = DlgUi.Text("", 0, "Fg", 14);
    private readonly TextBlock _status = DlgUi.Text("", 0, "Muted", 12);
    private readonly Button _rescan = DlgUi.Btn(Loc.T("Stor.Rescan"));
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _deleting;

    public StorageDialog(Window owner, Func<(StorageContext Ctx, IReadOnlyList<StorageAccount> Accounts)> state, ILog log)
    {
        _state = state; _log = log;
        DlgUi.Setup(this, owner, Loc.T("Stor.Title"));
        SizeToContent = SizeToContent.Height; Width = 560; MaxHeight = 700;

        var body = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        body.Children.Add(DlgUi.Text(Loc.T("Stor.Desc"), 0, "Muted", 12));
        _head.Margin = new Thickness(0, 10, 0, 2);
        _status.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(_head);
        body.Children.Add(_status);
        body.Children.Add(_rows);
        body.Children.Add(_clean);

        var close = DlgUi.Btn(Loc.T("Dlg.Close"), primary: true, isDefault: true, isCancel: true);
        close.Click += (_, _) => Close();
        _rescan.Click += (_, _) => StartScan();
        Content = DlgUi.Frame(Loc.T("Stor.Title"), body, new[] { _rescan, close }, DialogKind.None, "Bg", scroll: true);
        Loaded += (_, _) => StartScan();
        Closed += (_, _) => _cts?.Cancel();
        // Dang xoa thi khong cho dong (Dong/Esc/X): tranh thong bao len cua so da dong va xoa dang chay mo coi
        Closing += (_, e) => { if (_deleting) e.Cancel = true; };
    }

    private static Grid Line(string label, string size, Button? action = null, bool bold = false)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = DlgUi.Text(label, 0, "Fg", 13);
        l.TextTrimming = TextTrimming.CharacterEllipsis; l.TextWrapping = TextWrapping.NoWrap;
        l.ToolTip = label;
        if (bold) l.FontWeight = FontWeights.SemiBold;
        var s = DlgUi.Text(size, 0, "Fg", 13);
        s.Margin = new Thickness(12, 0, 0, 0); s.VerticalAlignment = VerticalAlignment.Center;
        l.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(s, 1); g.Children.Add(l); g.Children.Add(s);
        if (action != null) { Grid.SetColumn(action, 2); action.Margin = new Thickness(10, 0, 0, 0); g.Children.Add(action); }
        return g;
    }

    private string LabelFor(StorageRow r) => r.Group switch
    {
        StorageGroup.Account => r.IsWeb ? Loc.F("Stor.AccWeb", r.Label) : r.Label,
        StorageGroup.WebShared => Loc.T("Stor.WebShared"),
        StorageGroup.NoCap => Loc.T("Stor.NoCap"),
        StorageGroup.Cap => Loc.T("Stor.Cap"),
        StorageGroup.Logs => Loc.T("Stor.Logs"),
        StorageGroup.Avatars => Loc.T("Stor.Avatars"),
        StorageGroup.Leftover => Loc.T("Stor.Leftover"),
        _ => Loc.T("Stor.Other"),
    };

    private void StartScan()
    {
        if (_busy) return;
        _busy = true; _rescan.IsEnabled = false;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _rows.Children.Clear(); _clean.Children.Clear();
        _head.Text = Loc.T("Stor.Calculating"); _status.Text = "";
        var (ctx, accounts) = _state();
        Task.Run(() =>
        {
            try
            {
                var report = StorageScanner.Scan(ctx, accounts, r => Dispatcher.BeginInvoke(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    if (r.Group == StorageGroup.Account || r.Bytes > 0) _rows.Children.Add(Line(LabelFor(r), StorageScanner.FormatBytes(r.Bytes)));
                }), cts.Token);
                Dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) Finish(report); });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.Warn("storage: quet loi: " + ex.GetType().Name);
                Dispatcher.BeginInvoke(() => { _busy = false; _rescan.IsEnabled = true; _head.Text = ""; });
            }
        });
    }

    private void Finish(StorageReport report)
    {
        _busy = false; _rescan.IsEnabled = true;
        _head.Text = Loc.F("Stor.Total", StorageScanner.FormatBytes(report.TotalBytes));
        _status.Text = report.FreeBytes is { } f ? Loc.F("Stor.Free", StorageScanner.FormatBytes(f)) : "";
        RenderCleanup(report.Cleanup);
    }

    private string DescribeItem(CleanupCandidate c) => Loc.F("Stor." + "Kind." + c.Kind, c.Name);

    private void RenderCleanup(IReadOnlyList<SizedCandidate> list)
    {
        _clean.Children.Clear();
        var title = DlgUi.Text(Loc.T("Stor.Cleanable"), 0, "Acc", 13);
        title.FontWeight = FontWeights.Bold; title.Margin = new Thickness(0, 14, 0, 4);
        _clean.Children.Add(title);
        if (list.Count == 0) { _clean.Children.Add(DlgUi.Text(Loc.T("Stor.NothingToClean"), 0, "Muted", 12)); return; }
        foreach (var s in list)
        {
            var btn = new Button { Content = Loc.T("Stor.Clean"), Style = DlgUi.StyleOf("DlgSmallButton") };
            var item = s;
            btn.Click += (_, _) => CleanOne(item);
            _clean.Children.Add(Line(DescribeItem(s.Item), StorageScanner.FormatBytes(s.Bytes), btn));
        }
        if (list.Any(x => x.Item.Kind is CleanupKind.CapCopy or CleanupKind.OldNoCap))
            _clean.Children.Add(DlgUi.Text(Loc.T("Stor.Hardlink"), 0, "Muted", 12));
    }

    private void CleanOne(SizedCandidate s)
    {
        if (_busy) return;
        if (!MessageDialog.Ask(this, Loc.T("Stor.Title"), Loc.F("Stor.Confirm", DescribeItem(s.Item), StorageScanner.FormatBytes(s.Bytes)))) return;
        _busy = true; _deleting = true; _rescan.IsEnabled = false;
        var (ctx, _) = _state();   // trang thai moi nhat (chay/cau hinh) tai luc xoa
        Task.Run(() => StorageScanner.Delete(ctx, s.Item, _log)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _busy = false; _deleting = false;
            var r = t.Status == TaskStatus.RanToCompletion ? t.Result : new CleanupResult(false, 0, 0, "error");
            string msg = r.Ok ? Loc.F("Stor.Done", StorageScanner.FormatBytes(r.FreedBytes))
                : r.Reason == "partial" ? Loc.F("Stor.Partial", StorageScanner.FormatBytes(r.FreedBytes)) : Loc.T("Stor.Refused");
            MessageDialog.Notify(this, Loc.T("Stor.Title"), msg, r.Ok ? DialogKind.Success : DialogKind.Warning);
            StartScan();
        }));
    }
}
