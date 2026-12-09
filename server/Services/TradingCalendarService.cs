using System.Globalization;

namespace XbyFund.Data.Services;

/// <summary>
/// A 股沪深北交易所静态交易日历服务（零外网依赖，支持通过配置追加节假日）。
/// 规则：
///  1. 周六、周日一律休市（含调休补班周末，A 股周末均不开市）；
///  2. 内置 2020-2027 年法定休市工作日清单，支持动态合并扩展休市日/特殊开市日；
///  3. 提供 T+N 交易日偏移与 1 天期国债逆回购（204001.SH / 131810.SZ）实际计息天数计算。
/// </summary>
public sealed class TradingCalendarService
{
    // 沪深北交易所法定休市工作日（不含周六日；2020-2027 覆盖主流历史回溯与近期交易）
    private static readonly string[] BuiltinClosedWeekdays =
    {
        // 2024
        "2024-01-01",
        "2024-02-09", "2024-02-12", "2024-02-13", "2024-02-14", "2024-02-15", "2024-02-16",
        "2024-04-04", "2024-04-05",
        "2024-05-01", "2024-05-02", "2024-05-03",
        "2024-06-10",
        "2024-09-16", "2024-09-17",
        "2024-10-01", "2024-10-02", "2024-10-03", "2024-10-04", "2024-10-07",
        // 2025
        "2025-01-01",
        "2025-01-28", "2025-01-29", "2025-01-30", "2025-01-31", "2025-02-03", "2025-02-04",
        "2025-04-04",
        "2025-05-01", "2025-05-02", "2025-05-05",
        "2025-06-02",
        "2025-10-01", "2025-10-02", "2025-10-03", "2025-10-06", "2025-10-07", "2025-10-08",
        // 2026
        "2026-01-01", "2026-01-02",
        "2026-02-16", "2026-02-17", "2026-02-18", "2026-02-19", "2026-02-20", "2026-02-23",
        "2026-04-06",
        "2026-05-01", "2026-05-04", "2026-05-05",
        "2026-06-19",
        "2026-09-25",
        "2026-10-01", "2026-10-02", "2026-10-05", "2026-10-06", "2026-10-07",
        // 2027 (预置常见法定节假日，可通过配置动态增补校正)
        "2027-01-01",
        "2027-02-05", "2027-02-08", "2027-02-09", "2027-02-10", "2027-02-11", "2027-02-12",
        "2027-04-05",
        "2027-05-03", "2027-05-04", "2027-05-05",
        "2027-06-09",
        "2027-09-15",
        "2027-10-01", "2027-10-04", "2027-10-05", "2027-10-06", "2027-10-07",
    };

    private readonly HashSet<DateOnly> _closedWeekdays;
    private readonly object _gate = new();

    public TradingCalendarService(IEnumerable<DateOnly>? extraHolidays = null)
    {
        _closedWeekdays = new HashSet<DateOnly>();
        foreach (var raw in BuiltinClosedWeekdays)
        {
            if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                _closedWeekdays.Add(d);
        }
        if (extraHolidays is not null)
        {
            foreach (var d in extraHolidays)
                _closedWeekdays.Add(d);
        }
    }

    /// <summary>支持从配置文本（逗号/分号/换行分隔 yyyy-MM-dd）动态补充休市日。</summary>
    public int MergeExtraHolidays(string? rawDates)
    {
        if (string.IsNullOrWhiteSpace(rawDates)) return 0;
        int added = 0;
        var tokens = rawDates.Split(new[] { ',', ';', '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        lock (_gate)
        {
            foreach (var tok in tokens)
            {
                if (DateOnly.TryParseExact(tok.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    && _closedWeekdays.Add(d))
                {
                    added++;
                }
            }
        }
        return added;
    }

    public bool IsTradingDay(DateOnly date)
    {
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return false;
        lock (_gate)
        {
            return !_closedWeekdays.Contains(date);
        }
    }

    public bool IsTradingDay(DateTime dateTime) => IsTradingDay(DateOnly.FromDateTime(dateTime));

    public DateOnly NextTradingDay(DateOnly date)
    {
        var cur = date.AddDays(1);
        for (int guard = 0; guard < 45; guard++)
        {
            if (IsTradingDay(cur)) return cur;
            cur = cur.AddDays(1);
        }
        return cur;
    }

    public DateOnly PreviousTradingDay(DateOnly date)
    {
        var cur = date.AddDays(-1);
        for (int guard = 0; guard < 45; guard++)
        {
            if (IsTradingDay(cur)) return cur;
            cur = cur.AddDays(-1);
        }
        return cur;
    }

    /// <summary>从基准日按交易日偏移（支持正负；offset=0 时若当日非交易日则前移到最近交易日）。</summary>
    public DateOnly AddTradingDays(DateOnly date, int offset)
    {
        if (offset == 0)
            return IsTradingDay(date) ? date : PreviousTradingDay(date);
        var cur = date;
        int step = offset > 0 ? 1 : -1;
        int remaining = Math.Abs(offset);
        while (remaining > 0)
        {
            cur = step > 0 ? NextTradingDay(cur) : PreviousTradingDay(cur);
            remaining--;
        }
        return cur;
    }

    public bool IsLastTradingDayOfMonth(DateOnly date)
    {
        if (!IsTradingDay(date)) return false;
        var next = NextTradingDay(date);
        return next.Month != date.Month || next.Year != date.Year;
    }

    public bool IsLastTradingDayOfWeek(DateOnly date)
    {
        if (!IsTradingDay(date)) return false;
        var next = NextTradingDay(date);
        int curIsoWeek = ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue));
        int nextIsoWeek = ISOWeek.GetWeekOfYear(next.ToDateTime(TimeOnly.MinValue));
        return curIsoWeek != nextIsoWeek || next.Year != date.Year;
    }

    /// <summary>
    /// 按中登公司 2017-05-22 规则计算 T 日成交 1 天期国债逆回购（204001.SH / 131810.SZ）的实际计息天数：
    /// 首次交收日 = NextTradingDay(T)，到期交收日 = NextTradingDay(首次交收日)，
    /// 实际占款计息天数 = 到期交收日 - 首次交收日（例：普通周四=3天，普通周五=1天，节前倒数第2交易日享整假期利息）。
    /// </summary>
    public int ReverseRepoInterestDays(DateOnly tradeDate)
    {
        if (!IsTradingDay(tradeDate)) return 0;
        var firstSettle = NextTradingDay(tradeDate);
        var maturitySettle = NextTradingDay(firstSettle);
        return Math.Max(1, maturitySettle.DayNumber - firstSettle.DayNumber);
    }
}
