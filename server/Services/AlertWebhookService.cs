using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

public sealed class AlertChannelConfig
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>feishu | wecom | dingtalk | telegram | generic</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "feishu";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    /// <summary>Webhook URL（Telegram 模式填 https://api.telegram.org/bot&lt;TOKEN&gt;/sendMessage）。</summary>
    [JsonPropertyName("webhook_url")] public string WebhookUrl { get; set; } = "";
    /// <summary>仅 Telegram 使用的 chat_id。</summary>
    [JsonPropertyName("chat_id")] public string? ChatId { get; set; }
    /// <summary>最低推送级别：P0 (仅急停/严重合规) | P1 (含断线/成交) | P2 (全部)。</summary>
    [JsonPropertyName("min_level")] public string MinLevel { get; set; } = "P1";
    [JsonPropertyName("cooldown_sec")] public int CooldownSec { get; set; } = 30;
}

public sealed record AlertDeliveryRecord(
    long Ts,
    string ChannelName,
    string Kind,
    string Level,
    string Title,
    bool Ok,
    string Detail);

/// <summary>
/// 多渠道分级 Webhook 告警服务（飞书 / 企业微信 / 钉钉 / Telegram / 通用 JSON）。
/// - 持久化在既有 settings 表（key = alert_webhooks_json），零数据库迁移风险
/// - 内置按 (channel, dedupKey) 冷却去重，防止盘中告警风暴
/// - 严格 URL 安全校验：仅允许 http/https，拦截链路本地元数据地址（169.254.x.x / fe80::）
/// - 响应 API 时自动掩码 webhook_url 中的敏感 token 段
/// </summary>
public sealed class AlertWebhookService
{
    public const string SettingsKey = "alert_webhooks_json";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private readonly SettingsRepository _settings;
    private readonly ConcurrentDictionary<string, long> _cooldown = new();
    private readonly ConcurrentQueue<AlertDeliveryRecord> _history = new();
    private volatile List<AlertChannelConfig> _cached = new();
    private long _loadedAt;

    public AlertWebhookService(SettingsRepository settings) => _settings = settings;

    public static int LevelRank(string? level) => (level ?? "P2").Trim().ToUpperInvariant() switch
    {
        "P0" => 0,
        "P1" => 1,
        _ => 2
    };

    public static bool IsSafeWebhookUrl(string? raw, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw)) { error = "Webhook URL 不能为空"; return false; }
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)) { error = "URL 格式无效"; return false; }
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            error = "仅允许 https:// 或 http:// 协议";
            return false;
        }
        var host = uri.Host.Trim().ToLowerInvariant();
        if (host is "169.254.169.254" or "metadata.google.internal" or "metadata")
        {
            error = "禁止访问云元数据地址";
            return false;
        }
        if (IPAddress.TryParse(host, out var ip))
        {
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254)
            {
                error = "禁止访问链路本地地址 (169.254.0.0/16)";
                return false;
            }
            if (ip.IsIPv6LinkLocal)
            {
                error = "禁止访问 IPv6 链路本地地址";
                return false;
            }
        }
        return true;
    }

    public static string MaskUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return "***";
        var path = u.AbsolutePath;
        if (path.Length > 14) path = path[..8] + "••••" + path[^4..];
        var q = string.IsNullOrEmpty(u.Query) ? "" : "?••••";
        return $"{u.Scheme}://{u.Authority}{path}{q}";
    }

    public static string BuildPayloadJson(AlertChannelConfig ch, string level, string title, string body, long tsMs)
    {
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(tsMs).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
        var header = $"[{level}] QMT-SMC · {title}";
        var fullText = $"{header}\n{body}\n时间: {stamp}";
        var kind = (ch.Kind ?? "generic").Trim().ToLowerInvariant();
        return kind switch
        {
            "feishu" => JsonSerializer.Serialize(new
            {
                msg_type = "interactive",
                card = new
                {
                    header = new
                    {
                        title = new { tag = "plain_text", content = header },
                        template = level == "P0" ? "red" : level == "P1" ? "orange" : "blue"
                    },
                    elements = new object[]
                    {
                        new { tag = "markdown", content = $"{body}\n\n<font color='grey'>时间：{stamp}</font>" }
                    }
                }
            }),
            "wecom" => JsonSerializer.Serialize(new
            {
                msgtype = "markdown",
                markdown = new { content = $"### {header}\n{body}\n> {stamp}" }
            }),
            "dingtalk" => JsonSerializer.Serialize(new
            {
                msgtype = "markdown",
                markdown = new { title = header, text = $"### {header}\n\n{body}\n\n> {stamp}" }
            }),
            "telegram" => JsonSerializer.Serialize(new
            {
                chat_id = ch.ChatId ?? "",
                text = fullText,
                disable_web_page_preview = true
            }),
            _ => JsonSerializer.Serialize(new
            {
                source = "qmt-smc-platform",
                level,
                title,
                message = body,
                timestamp_ms = tsMs,
                time_cst = stamp
            })
        };
    }

    public async Task<List<AlertChannelConfig>> GetChannelsAsync(bool forceReload = false)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!forceReload && now - Interlocked.Read(ref _loadedAt) < 15_000)
            return _cached;
        try
        {
            var raw = await _settings.GetAsync(SettingsKey);
            var list = string.IsNullOrWhiteSpace(raw)
                ? new List<AlertChannelConfig>()
                : JsonSerializer.Deserialize<List<AlertChannelConfig>>(raw) ?? new List<AlertChannelConfig>();
            _cached = list;
            Interlocked.Exchange(ref _loadedAt, now);
            return list;
        }
        catch
        {
            return _cached;
        }
    }

    public async Task<List<object>> GetMaskedChannelsAsync()
    {
        var list = await GetChannelsAsync(forceReload: true);
        return list.Select(c => (object)new
        {
            id = c.Id,
            name = c.Name,
            kind = c.Kind,
            enabled = c.Enabled,
            has_url = !string.IsNullOrWhiteSpace(c.WebhookUrl),
            webhook_url_masked = MaskUrl(c.WebhookUrl),
            chat_id = c.ChatId ?? "",
            min_level = c.MinLevel,
            cooldown_sec = c.CooldownSec
        }).ToList();
    }

    public async Task<(bool Ok, string? Error, int Count)> SaveChannelsAsync(List<AlertChannelConfig> incoming)
    {
        var existing = await GetChannelsAsync(forceReload: true);
        var byId = existing.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var clean = new List<AlertChannelConfig>();

        foreach (var item in (incoming ?? new()).Take(20))
        {
            var id = string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString("N")[..10] : item.Id.Trim();
            var url = (item.WebhookUrl ?? "").Trim();
            if (string.IsNullOrEmpty(url) && byId.TryGetValue(id, out var prev))
                url = prev.WebhookUrl;
            if (!IsSafeWebhookUrl(url, out var err))
                return (false, $"通道「{item.Name}」: {err}", 0);

            var kind = (item.Kind ?? "feishu").Trim().ToLowerInvariant();
            if (kind is not ("feishu" or "wecom" or "dingtalk" or "telegram" or "generic"))
                kind = "generic";
            var minLv = (item.MinLevel ?? "P1").Trim().ToUpperInvariant();
            if (minLv is not ("P0" or "P1" or "P2")) minLv = "P1";

            clean.Add(new AlertChannelConfig
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(item.Name) ? kind.ToUpperInvariant() : item.Name.Trim(),
                Kind = kind,
                Enabled = item.Enabled,
                WebhookUrl = url,
                ChatId = (item.ChatId ?? "").Trim(),
                MinLevel = minLv,
                CooldownSec = Math.Clamp(item.CooldownSec, 0, 3600)
            });
        }

        var json = JsonSerializer.Serialize(clean);
        await _settings.SetAsync(SettingsKey, json);
        _cached = clean;
        Interlocked.Exchange(ref _loadedAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return (true, null, clean.Count);
    }

    public IReadOnlyList<AlertDeliveryRecord> RecentHistory(int limit = 50)
        => _history.Reverse().Take(Math.Clamp(limit, 1, 100)).ToList();

    /// <summary>非阻塞分级广播告警（用于实盘主路径，绝不抛出异常阻塞交易）。</summary>
    public void FireAndForget(string level, string title, string body, string? dedupKey = null)
    {
        _ = Task.Run(async () =>
        {
            try { await DispatchAsync(level, title, body, dedupKey, ignoreCooldown: false); }
            catch { /* isolated */ }
        });
    }

    public async Task<List<AlertDeliveryRecord>> DispatchAsync(
        string level,
        string title,
        string body,
        string? dedupKey = null,
        bool ignoreCooldown = false,
        string? onlyChannelId = null,
        CancellationToken ct = default)
    {
        var list = await GetChannelsAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rank = LevelRank(level);
        var sent = new List<AlertDeliveryRecord>();

        foreach (var ch in list)
        {
            if (onlyChannelId is not null)
            {
                if (!string.Equals(ch.Id, onlyChannelId, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else
            {
                if (!ch.Enabled) continue;
                if (rank > LevelRank(ch.MinLevel)) continue;
            }

            if (!ignoreCooldown && ch.CooldownSec > 0 && !string.IsNullOrEmpty(dedupKey))
            {
                var ck = $"{ch.Id}:{dedupKey}";
                var prev = _cooldown.GetOrAdd(ck, 0L);
                if (now - prev < ch.CooldownSec * 1000L) continue;
                _cooldown[ck] = now;
                if (_cooldown.Count > 2048) _cooldown.Clear();
            }

            var rec = await SendOneAsync(ch, level.ToUpperInvariant(), title, body, now, ct);
            RecordHistory(rec);
            sent.Add(rec);
        }
        return sent;
    }

    private static async Task<AlertDeliveryRecord> SendOneAsync(
        AlertChannelConfig ch, string level, string title, string body, long tsMs, CancellationToken ct)
    {
        if (!IsSafeWebhookUrl(ch.WebhookUrl, out var err))
            return new(tsMs, ch.Name, ch.Kind, level, title, false, err ?? "invalid url");
        try
        {
            var json = BuildPayloadJson(ch, level, title, body, tsMs);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(ch.WebhookUrl, content, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (text.Length > 160) text = text[..160] + "...";
            return new(tsMs, ch.Name, ch.Kind, level, title, resp.IsSuccessStatusCode,
                resp.IsSuccessStatusCode ? $"HTTP {(int)resp.StatusCode}" : $"HTTP {(int)resp.StatusCode}: {text}");
        }
        catch (Exception ex)
        {
            return new(tsMs, ch.Name, ch.Kind, level, title, false, ex.Message);
        }
    }

    private void RecordHistory(AlertDeliveryRecord rec)
    {
        _history.Enqueue(rec);
        while (_history.Count > 100) _history.TryDequeue(out _);
    }
}
