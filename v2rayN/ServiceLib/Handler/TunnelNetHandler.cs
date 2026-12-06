using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Manager;
using ServiceLib.Models;

namespace ServiceLib.Handler;

public static class TunnelNetHandler
{
    public const string ChannelId = "tuunnel_net";
    public const string ChannelWebUrl = $"https://t.me/s/{ChannelId}";
    public const string ChannelLink = $"https://t.me/{ChannelId}";

    private static readonly Regex ConfigRegex = new(
        @"(vless|vmess|trojan|ss|hy2|hysteria2|tuic|wireguard|npvtunnel)://[^\s""'<>\\]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string StatsFile = Utils.GetConfigPath("tunnelnet_traffic.json");

    public static async Task<int> AddBatchServersAsync(Config config, string batch)
    {
        try
        {
            var asm = typeof(TunnelNetHandler).Assembly;
            var method = asm.GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                .FirstOrDefault(m => m.Name == "AddBatchServers" && m.GetParameters().Length >= 2);

            if (method == null) return 0;

            var parameters = method.GetParameters();
            var args = new object?[parameters.Length];
            args[0] = config;
            args[1] = batch;
            if (parameters.Length > 2) args[2] = config.SubIndexId;
            if (parameters.Length > 3) args[3] = false;

            var result = method.Invoke(null, args);
            if (result is Task<int> taskInt) return await taskInt;
            if (result is int count) return count;
        }
        catch { }
        return 0;
    }

    public static async Task<(int ImportedCount, string Message)> CollectAndImportAsync(Config config)
    {
        try
        {
            var handler = new HttpClientHandler();
            var localPort = AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
            if (localPort > 0)
            {
                handler.Proxy = new WebProxy($"http://127.0.0.1:{localPort}");
                handler.UseProxy = true;
            }

            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

            string html;
            try
            {
                html = await client.GetStringAsync(ChannelWebUrl);
            }
            catch
            {
                using var directClient = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
                directClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                html = await directClient.GetStringAsync(ChannelWebUrl);
            }

            var clean = html.Replace("&amp;", "&").Replace("<br/>", "\n").Replace("<br>", "\n");
            var matches = ConfigRegex.Matches(clean);

            var validUris = new HashSet<string>();
            foreach (Match m in matches)
            {
                var raw = m.Value.TrimEnd('.', ',', ';', ')');
                if (raw.StartsWith("npvtunnel://", StringComparison.OrdinalIgnoreCase))
                {
                    var converted = ConvertNpvToStandardUri(raw);
                    if (!string.IsNullOrWhiteSpace(converted))
                        validUris.Add(converted);
                }
                else
                {
                    validUris.Add(raw);
                }
            }

            if (validUris.Count == 0)
                return (0, "کانفیگ جدیدی در پست‌های اخیر @tuunnel_net پیدا نشد.");

            var batch = string.Join("\n", validUris);
            var added = await AddBatchServersAsync(config, batch);
            return (added, $"{added} سرور از @tuunnel_net به v2rayN اضافه شد!");
        }
        catch (Exception ex)
        {
            return (0, $"خطا در ارتباط با تلگرام: {ex.Message}");
        }
    }

    public static string? ConvertNpvToStandardUri(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return null;
        var cleaned = rawInput.Trim();
        var payload = cleaned.StartsWith("npvtunnel://", StringComparison.OrdinalIgnoreCase)
            ? cleaned["npvtunnel://".Length..]
            : cleaned;

        string decoded;
        try
        {
            var norm = payload.Replace('-', '+').Replace('_', '/');
            norm = norm.PadRight(norm.Length + (4 - norm.Length % 4) % 4, '=');
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(norm));
        }
        catch
        {
            decoded = payload;
        }

        var directMatch = Regex.Match(decoded, @"(vless|vmess|trojan|ss|hy2|hysteria2|tuic)://[^\s""'<>]+", RegexOptions.IgnoreCase);
        if (directMatch.Success)
            return directMatch.Value;

        if (decoded.TrimStart().StartsWith("{"))
        {
            try
            {
                using var doc = JsonDocument.Parse(decoded);
                var root = doc.RootElement;
                string GetStr(string key, string def = "") =>
                    root.TryGetProperty(key, out var val) ? val.ToString() : def;

                var proto = GetStr("protocol", "vless").ToLowerInvariant();
                var addr = GetStr("address");
                if (string.IsNullOrEmpty(addr)) addr = GetStr("host");
                var port = GetStr("port", "443");
                var uid = GetStr("id");
                if (string.IsNullOrEmpty(uid)) uid = GetStr("uuid");
                var remark = Uri.EscapeDataString(GetStr("remark", "TunnelNet-NPV"));
                var net = GetStr("network", "ws");
                var path = Uri.EscapeDataString(GetStr("path", "/"));
                var sni = GetStr("sni", addr);
                var sec = GetStr("security", "tls");

                if (!string.IsNullOrEmpty(addr) && !string.IsNullOrEmpty(uid))
                    return $"{proto}://{uid}@{addr}:{port}?encryption=none&security={sec}&sni={sni}&type={net}&path={path}#{remark}";
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    public record TrafficData(long TotalRx, long TotalTx);

    public static (long Rx, long Tx) GetCurrentAdapterBytes()
    {
        long rx = 0, tx = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            var stats = nic.GetIPv4Statistics();
            rx += stats.BytesReceived;
            tx += stats.BytesSent;
        }
        return (rx, tx);
    }

    public static TrafficData LoadSavedTraffic()
    {
        try
        {
            if (File.Exists(StatsFile))
                return JsonSerializer.Deserialize<TrafficData>(File.ReadAllText(StatsFile)) ?? new TrafficData(0, 0);
        }
        catch { }
        return new TrafficData(0, 0);
    }

    public static void SaveTraffic(long totalRx, long totalTx)
    {
        try
        {
            File.WriteAllText(StatsFile, JsonSerializer.Serialize(new TrafficData(totalRx, totalTx)));
        }
        catch { }
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double val = Math.Max(0, bytes);
        int i = 0;
        while (val >= 1024 && i < units.Length - 1)
        {
            val /= 1024;
            i++;
        }
        return i == 0 ? $"{val:0} B" : $"{val:0.00} {units[i]}";
    }
}
