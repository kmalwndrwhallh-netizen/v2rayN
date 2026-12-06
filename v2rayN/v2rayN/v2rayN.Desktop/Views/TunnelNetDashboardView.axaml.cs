using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ServiceLib.Enums;
using ServiceLib.Handler;
using ServiceLib.Handler.SysProxy;
using ServiceLib.Models;

namespace v2rayN.Desktop.Views;

public partial class TunnelNetDashboardView : UserControl
{
    private readonly DispatcherTimer _timer;
    private bool _isConnected;
    private DateTime _connectedAt;
    private long _startRx, _startTx, _lastRx, _lastTx;
    private long _savedRx, _savedTx;

    public TunnelNetDashboardView()
    {
        InitializeComponent();

        var saved = TunnelNetHandler.LoadSavedTraffic();
        _savedRx = saved.TotalRx;
        _savedTx = saved.TotalTx;
        DlTotalText.Text = $"کل: {TunnelNetHandler.FormatBytes(_savedRx)}";
        UlTotalText.Text = $"کل: {TunnelNetHandler.FormatBytes(_savedTx)}";

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTimerTick;
        _timer.Start();
    }

    private static Config? GetConfig()
    {
        var asm = typeof(TunnelNetHandler).Assembly;
        foreach (var typeName in new[] { "AppHandler", "AppManager", "LazyConfig" })
        {
            var type = asm.GetTypes().FirstOrDefault(t => t.Name == typeName);
            if (type == null) continue;
            var instance = type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (instance == null) continue;
            var cfg = type.GetProperty("Config", BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance) as Config;
            if (cfg != null) return cfg;
        }
        return null;
    }

    private async void OnPowerClick(object? sender, RoutedEventArgs e)
    {
        var config = GetConfig();
        if (config == null)
        {
            ActionLogText.Text = "خطا در دسترسی به تنظیمات هسته v2rayN.";
            return;
        }

        if (!_isConnected)
        {
            config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedChange;
            await SysProxyHandler.UpdateSysProxy(config, false);

            var (rx, tx) = TunnelNetHandler.GetCurrentAdapterBytes();
            _startRx = _lastRx = rx;
            _startTx = _lastTx = tx;
            _connectedAt = DateTime.Now;
            _isConnected = true;

            PowerBtn.Background = SolidColorBrush.Parse("#064E3B");
            PowerBtn.BorderBrush = SolidColorBrush.Parse("#10B981");
            PowerIcon.Foreground = SolidColorBrush.Parse("#10B981");
            PowerLabel.Text = "متصل شد";
            StatusDot.Fill = SolidColorBrush.Parse("#10B981");
            StatusBadgeText.Text = "پروکسی سیستم فعال";
            ActionLogText.Text = "اتصال برقرار شد (همه پروتکل‌های Xray و sing-box فعال).";
        }
        else
        {
            var (rx, tx) = TunnelNetHandler.GetCurrentAdapterBytes();
            _savedRx += Math.Max(0, rx - _startRx);
            _savedTx += Math.Max(0, tx - _startTx);
            TunnelNetHandler.SaveTraffic(_savedRx, _savedTx);

            config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedClear;
            await SysProxyHandler.UpdateSysProxy(config, false);
            _isConnected = false;

            PowerBtn.Background = SolidColorBrush.Parse("#13233A");
            PowerBtn.BorderBrush = SolidColorBrush.Parse("#38BDF8");
            PowerIcon.Foreground = SolidColorBrush.Parse("#38BDF8");
            PowerLabel.Text = "اتصال";
            TimerText.Text = "00:00:00";
            StatusDot.Fill = SolidColorBrush.Parse("#38BDF8");
            StatusBadgeText.Text = "قطع شد";
            LiveSpeedText.Text = "سرعت لحظه‌ای: ↓ 0 B/s  |  ↑ 0 B/s";
        }
    }

    private async void OnCollectClick(object? sender, RoutedEventArgs e)
    {
        var config = GetConfig();
        if (config == null)
        {
            ActionLogText.Text = "خطا در دسترسی به تنظیمات هسته v2rayN.";
            return;
        }

        CollectBtn.IsEnabled = false;
        ActionLogText.Text = "در حال شکار کانفیگ از @tuunnel_net ...";

        var (count, msg) = await TunnelNetHandler.CollectAndImportAsync(config);
        ActionLogText.Text = msg;

        if (count > 0)
            ActiveServerText.Text = $"{count} سرور جدید به تب «سرورها» اضافه شد!";

        CollectBtn.IsEnabled = true;
    }

    private async void OnImportNpvClick(object? sender, RoutedEventArgs e)
    {
        var config = GetConfig();
        if (config == null)
        {
            ActionLogText.Text = "خطا در دسترسی به تنظیمات هسته v2rayN.";
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
       string? text = null;
        var cb = topLevel?.Clipboard;
        if (cb != null)
        {
            var m = cb.GetType().GetMethod("GetTextAsync") ?? cb.GetType().GetMethod("TryGetTextAsync")
                ?? typeof(TopLevel).GetProperty("Clipboard")?.PropertyType.Assembly.GetTypes()
                    .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    .FirstOrDefault(x => (x.Name == "TryGetTextAsync" || x.Name == "GetTextAsync") && x.GetParameters().Length == 1);
            if (m != null && m.Invoke(m.IsStatic ? null : cb, m.IsStatic ? new object[] { cb } : null) is Task<string?> t)
                text = await t;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            ActionLogText.Text = "کلیپ‌بورد خالی است.";
            return;
        }

        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var convertedList = new List<string>();
        foreach (var line in lines)
        {
            if (line.Trim().StartsWith("npvtunnel://", StringComparison.OrdinalIgnoreCase) || line.Trim().StartsWith("{"))
            {
                var uri = TunnelNetHandler.ConvertNpvToStandardUri(line);
                if (!string.IsNullOrWhiteSpace(uri)) convertedList.Add(uri);
            }
            else
            {
                convertedList.Add(line.Trim());
            }
        }

        if (convertedList.Count == 0)
        {
            ActionLogText.Text = "کانفیگ معتبر یا NPV باز پیدا نشد.";
            return;
        }

        var added = await TunnelNetHandler.AddBatchServersAsync(
            config,
            string.Join("\n", convertedList));

        ActionLogText.Text = added > 0
            ? $"{added} کانفیگ با موفقیت به هسته v2rayN اضافه شد!"
            : "کانفیگی اضافه نشد (ممکن است فایل NPV قفل‌شده باشد).";
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (!_isConnected) return;

        var span = DateTime.Now - _connectedAt;
        TimerText.Text = $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";

        var (rx, tx) = TunnelNetHandler.GetCurrentAdapterBytes();
        var sessRx = Math.Max(0, rx - _startRx);
        var sessTx = Math.Max(0, tx - _startTx);
        var spdRx = Math.Max(0, rx - _lastRx);
        var spdTx = Math.Max(0, tx - _lastTx);
        _lastRx = rx;
        _lastTx = tx;

        DlSessionText.Text = TunnelNetHandler.FormatBytes(sessRx);
        UlSessionText.Text = TunnelNetHandler.FormatBytes(sessTx);
        DlTotalText.Text = $"کل: {TunnelNetHandler.FormatBytes(_savedRx + sessRx)}";
        UlTotalText.Text = $"کل: {TunnelNetHandler.FormatBytes(_savedTx + sessTx)}";
        LiveSpeedText.Text = $"سرعت لحظه‌ای: ↓ {TunnelNetHandler.FormatBytes(spdRx)}/s  |  ↑ {TunnelNetHandler.FormatBytes(spdTx)}/s";
    }

    private void OnOpenTelegramClick(object? sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo(TunnelNetHandler.ChannelLink) { UseShellExecute = true });
    }
}
