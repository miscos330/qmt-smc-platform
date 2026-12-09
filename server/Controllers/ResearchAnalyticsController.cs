using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using XbyFund.Data.Services;

namespace XbyFund.Web.Controllers;

/// <summary>只读投研分析与风控排雷查询接口（仅管理员，供 Web 看板与只读 STDIO MCP 消费）。</summary>
[ApiController]
[Route("api/web")]
[Authorize(Policy = "AdminOnly")]
[EnableRateLimiting("web")]
public sealed class ResearchAnalyticsController : ControllerBase
{
    private readonly PickOutcomeEvaluator _outcomes;
    private readonly MarketSentimentService _sentiment;
    private readonly AnnouncementRiskService _annRisk;
    private readonly TradingCalendarService _calendar;

    public ResearchAnalyticsController(
        PickOutcomeEvaluator outcomes,
        MarketSentimentService sentiment,
        AnnouncementRiskService annRisk,
        TradingCalendarService calendar)
    {
        _outcomes = outcomes;
        _sentiment = sentiment;
        _annRisk = annRisk;
        _calendar = calendar;
    }

    [HttpGet("picks/outcomes")]
    public async Task<IActionResult> PickOutcomes(
        [FromQuery] int limit = 100,
        [FromQuery] bool refresh = false,
        CancellationToken ct = default)
    {
        var (items, cohorts) = await _outcomes.EvaluateRecentAsync(limit, refresh, ct);
        return Ok(new { ok = true, count = items.Count, cohorts, items });
    }

    [HttpGet("market/sentiment")]
    public async Task<IActionResult> MarketSentiment(
        [FromQuery] int days = 30,
        [FromQuery] bool refresh = false,
        CancellationToken ct = default)
    {
        MarketSentimentService.SentimentSnapshotDto? latest = null;
        if (refresh)
            latest = await _sentiment.CaptureAndSaveAsync(null, ct);
        var items = await _sentiment.GetRecentAsync(days, ct);
        latest ??= items.FirstOrDefault();
        return Ok(new { ok = true, latest, count = items.Count, items });
    }

    [HttpGet("risk/announcements")]
    public async Task<IActionResult> AnnouncementRisk(
        [FromQuery] string symbol,
        [FromQuery] string? name = null,
        [FromQuery] int days = 30,
        CancellationToken ct = default)
    {
        var norm = MarketBarsService.NormalizeSymbol(symbol);
        if (string.IsNullOrEmpty(norm))
            return BadRequest(new { ok = false, msg = "无效的 A 股标的代码" });
        var assessment = await _annRisk.AssessSymbolAsync(norm, name, days, ct);
        return Ok(new { ok = true, assessment });
    }

    [HttpGet("calendar/status")]
    public IActionResult CalendarStatus([FromQuery] string? date = null)
    {
        var d = !string.IsNullOrWhiteSpace(date) && DateOnly.TryParse(date, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(DateTime.Now);
        return Ok(new
        {
            ok = true,
            date = d.ToString("yyyy-MM-dd"),
            is_trading_day = _calendar.IsTradingDay(d),
            previous_trading_day = _calendar.PreviousTradingDay(d).ToString("yyyy-MM-dd"),
            next_trading_day = _calendar.NextTradingDay(d).ToString("yyyy-MM-dd"),
            reverse_repo_interest_days = _calendar.ReverseRepoInterestDays(d)
        });
    }
}
