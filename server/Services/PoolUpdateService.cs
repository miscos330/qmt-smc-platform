using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// 收盘后自动更新股票池的调度器（BackgroundService）。每 ~2 分钟 tick：
/// 在 China Standard Time 的真实 A 股交易日（跳过周末与法定节假日）、到达设定时刻(默认 15:30)、且今日未跑过时，触发 PoolUpdateOrchestrator。
/// 设置(server_settings)：auto_scan_enabled(总开关) / pool_update_period(daily|weekly|monthly|off,默认daily) /
/// pool_update_time(HH:mm,默认15:30) / pool_last_update_date(防重复,自动写) / trading_calendar_extra_holidays(可选追加节假日)。
/// </summary>
public sealed class PoolUpdateService : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(2);
    private readonly PoolUpdateOrchestrator _orch;
    private readonly SettingsRepository _settings;
    private readonly TradingCalendarService _calendar;
    private readonly ILogger<PoolUpdateService> _log;

    public PoolUpdateService(PoolUpdateOrchestrator orch, SettingsRepository settings,
        TradingCalendarService calendar, ILogger<PoolUpdateService> log)
    {
        _orch = orch; _settings = settings; _calendar = calendar; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await TickAsync(stoppingToken); }
            catch (Exception ex) { _log.LogWarning(ex, "[pool-update] 调度 tick 异常"); }
            try { await Task.Delay(Tick, stoppingToken); } catch { break; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        if (_orch.IsRunning) return;
        if ((await _settings.GetAsync("auto_scan_enabled")) != "true") return;

        var period = (await _settings.GetAsync("pool_update_period")) ?? "daily";
        if (period == "off") return;

        var now = NowChina();
        var todayDate = DateOnly.FromDateTime(now);
        _calendar.MergeExtraHolidays(await _settings.GetAsync("trading_calendar_extra_holidays"));
        if (!_calendar.IsTradingDay(todayDate)) return;

        if (!ReachedTime(now, (await _settings.GetAsync("pool_update_time")) ?? "15:30")) return;

        // 周期闸：weekly 仅本周最后一个交易日；monthly 仅当月最后一个交易日
        if (period == "weekly" && !_calendar.IsLastTradingDayOfWeek(todayDate)) return;
        if (period == "monthly" && !_calendar.IsLastTradingDayOfMonth(todayDate)) return;

        var today = now.ToString("yyyy-MM-dd");
        if ((await _settings.GetAsync("pool_last_update_date")) == today) return;   // 今日已跑

        _log.LogInformation("[pool-update] 调度触发 period={Period} time={Time}", period, now.ToString("HH:mm"));
        await _orch.RunAsync("schedule", ct);
        // 仅"非跳过"（确有执行）才记今日已跑；无客户端跳过则保留可重试（客户端稍后上线即可补跑）。
        if (!_orch.CurrentSummary.StartsWith("跳过", StringComparison.Ordinal))
            await _settings.SetAsync("pool_last_update_date", today);
    }

    private static DateTime NowChina()
    {
        try { return TimeZoneInfo.ConvertTime(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("China Standard Time")); }
        catch { return DateTime.Now; }   // 兜底：本机即中国时区
    }

    private static bool ReachedTime(DateTime now, string hhmm)
    {
        var parts = (hhmm ?? "").Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) { h = 15; m = 30; }
        return now.TimeOfDay >= new TimeSpan(h, m, 0);
    }

    private static bool IsLastWeekdayOfMonth(DateTime now)
    {
        var last = new DateTime(now.Year, now.Month, DateTime.DaysInMonth(now.Year, now.Month));
        while (last.DayOfWeek == DayOfWeek.Saturday || last.DayOfWeek == DayOfWeek.Sunday) last = last.AddDays(-1);
        return now.Date == last.Date;
    }
}
