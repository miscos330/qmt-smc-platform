using XbyFund.Core.Contracts;

namespace XbyFund.Data.Services;

/// <summary>
/// 纯函数 SMC / ICT 图表结构计算器（用于公开行情兜底或仅回报 OHLCV 时的结构补全）：
/// - 3-bar Fair Value Gap (FVG)，定义与 client/xbysmc_client.py ICTEngine.IctFVG 一致
/// - Pivot Swing BOS / CHoCH 水平结构线（internal=5, swing=15）
/// - Order Block (OB) 供需区间（突破前最近反向 K 线高低点，含回踩/跌破标记）
/// - ATR(14) 及 2x ATR 多头移动止损参考线
/// </summary>
public static class SmcStructureAnalyzer
{
    public sealed record AnalysisResult(
        List<StructureLineDto> Structures,
        List<ZoneBoxDto> Obs,
        List<ZoneBoxDto> Fvgs,
        List<AtrPointDto> Atr);

    public static AnalysisResult Analyze(IReadOnlyList<OhlcvBarDto> rawBars, double atrMult = 2.0, int maxZones = 18, int maxLines = 24)
    {
        var structures = new List<StructureLineDto>();
        var obs = new List<ZoneBoxDto>();
        var fvgs = new List<ZoneBoxDto>();
        var atr = new List<AtrPointDto>();

        if (rawBars is null || rawBars.Count < 5)
            return new(structures, obs, fvgs, atr);

        var bars = new List<OhlcvBarDto>(rawBars.Count);
        foreach (var b in rawBars)
        {
            if (b.Timestamp > 0 && IsValidPx(b.Open) && IsValidPx(b.High) && IsValidPx(b.Low) && IsValidPx(b.Close))
                bars.Add(b);
        }
        int n = bars.Count;
        if (n < 5) return new(structures, obs, fvgs, atr);

        long lastTs = bars[n - 1].Timestamp;

        // 1. ATR(14) & 2x ATR trailing stop reference
        const int atrLen = 14;
        double trSum = 0;
        double curAtr = 0;
        for (int i = 0; i < n; i++)
        {
            var b = bars[i];
            double prevClose = i > 0 ? bars[i - 1].Close : b.Open;
            double tr = Math.Max(b.High - b.Low, Math.Max(Math.Abs(b.High - prevClose), Math.Abs(b.Low - prevClose)));
            if (i < atrLen)
            {
                trSum += tr;
                curAtr = trSum / (i + 1);
            }
            else
            {
                curAtr = (curAtr * (atrLen - 1) + tr) / atrLen;
            }
            atr.Add(new AtrPointDto
            {
                Timestamp = b.Timestamp,
                Value = Math.Round(curAtr, 4),
                StopLong = Math.Round(Math.Max(0, b.Close - curAtr * atrMult), 3)
            });
        }

        // 2. 3-bar Fair Value Gaps (bull: low[i] > high[i-2]; bear: high[i] < low[i-2])
        var allFvgs = new List<(int idx, ZoneBoxDto box)>();
        for (int i = 2; i < n; i++)
        {
            var b0 = bars[i - 2];
            var b2 = bars[i];
            double refPx = Math.Max(0.01, b2.Close);
            if (b2.Low > b0.High && (b2.Low - b0.High) / refPx >= 0.0015)
            {
                allFvgs.Add((i, new ZoneBoxDto
                {
                    Type = "fvg",
                    Bull = true,
                    Top = Math.Round(b2.Low, 3),
                    Bottom = Math.Round(b0.High, 3),
                    StartTs = b0.Timestamp,
                    EndTs = lastTs,
                    Active = true
                }));
            }
            else if (b2.High < b0.Low && (b0.Low - b2.High) / refPx >= 0.0015)
            {
                allFvgs.Add((i, new ZoneBoxDto
                {
                    Type = "fvg",
                    Bull = false,
                    Top = Math.Round(b0.Low, 3),
                    Bottom = Math.Round(b2.High, 3),
                    StartTs = b0.Timestamp,
                    EndTs = lastTs,
                    Active = true
                }));
            }
        }
        foreach (var (idx, box) in allFvgs)
        {
            for (int j = idx + 1; j < n; j++)
            {
                if (box.Bull && bars[j].Low <= box.Bottom)
                {
                    box.Active = false;
                    box.EndTs = bars[j].Timestamp;
                    break;
                }
                if (!box.Bull && bars[j].High >= box.Top)
                {
                    box.Active = false;
                    box.EndTs = bars[j].Timestamp;
                    break;
                }
            }
        }
        // Keep active FVGs plus most recent mitigated ones
        fvgs.AddRange(allFvgs
            .Select(x => x.box)
            .OrderByDescending(x => x.Active)
            .ThenByDescending(x => x.StartTs)
            .Take(maxZones)
            .OrderBy(x => x.StartTs));

        // 3. Pivot Swing BOS / CHoCH + Order Blocks
        DetectScale(bars, len: 5, scale: "internal", structures, obs);
        if (n >= 40)
            DetectScale(bars, len: 14, scale: "swing", structures, null);

        // Trim to most recent lines & OB zones for crisp rendering
        var trimmedLines = structures
            .OrderByDescending(s => s.EndTs)
            .Take(maxLines)
            .OrderBy(s => s.StartTs)
            .ToList();

        // Update OB breaker / mitigation state
        foreach (var ob in obs)
        {
            int startIdx = FindIndexAtOrAfter(bars, ob.StartTs);
            ob.EndTs = lastTs;
            for (int j = startIdx + 2; j < n; j++)
            {
                if (ob.Bull && bars[j].Close < ob.Bottom)
                {
                    ob.Active = false;
                    ob.Breaker = true;
                    ob.EndTs = bars[j].Timestamp;
                    break;
                }
                if (!ob.Bull && bars[j].Close > ob.Top)
                {
                    ob.Active = false;
                    ob.Breaker = true;
                    ob.EndTs = bars[j].Timestamp;
                    break;
                }
            }
        }

        var trimmedObs = obs
            .OrderByDescending(o => o.Active)
            .ThenByDescending(o => o.StartTs)
            .Take(maxZones)
            .OrderBy(o => o.StartTs)
            .ToList();

        return new(trimmedLines, trimmedObs, fvgs, atr);
    }

    private static void DetectScale(
        List<OhlcvBarDto> bars,
        int len,
        string scale,
        List<StructureLineDto> structures,
        List<ZoneBoxDto>? obs)
    {
        int n = bars.Count;
        if (n < len * 2 + 2) return;

        double? topLevel = null;
        int topIdx = -1;
        bool topCrossed = true;

        double? btmLevel = null;
        int btmIdx = -1;
        bool btmCrossed = true;

        int trend = 0; // 1=bull, -1=bear

        for (int i = len; i < n; i++)
        {
            int cand = i - len;
            if (cand >= len)
            {
                bool isPh = true, isPl = true;
                double ch = bars[cand].High, cl = bars[cand].Low;
                for (int k = cand - len; k <= cand + len; k++)
                {
                    if (k == cand) continue;
                    if (bars[k].High >= ch) isPh = false;
                    if (bars[k].Low <= cl) isPl = false;
                    if (!isPh && !isPl) break;
                }
                if (isPh) { topLevel = ch; topIdx = cand; topCrossed = false; }
                if (isPl) { btmLevel = cl; btmIdx = cand; btmCrossed = false; }
            }

            double close = bars[i].Close;
            if (topLevel.HasValue && !topCrossed && close > topLevel.Value)
            {
                topCrossed = true;
                var kind = trend == -1 ? "CHoCH" : "BOS";
                trend = 1;
                structures.Add(new StructureLineDto
                {
                    Kind = kind,
                    Bull = true,
                    Level = Math.Round(topLevel.Value, 3),
                    StartTs = bars[topIdx].Timestamp,
                    EndTs = bars[i].Timestamp,
                    Scale = scale
                });
                if (obs != null)
                {
                    // Last bearish candle between pivot high and breakout (or lowest candle in range)
                    int obIdx = FindLastOpposingCandle(bars, Math.Max(0, topIdx), i - 1, wantBearish: true);
                    obs.Add(new ZoneBoxDto
                    {
                        Type = "ob",
                        Bull = true,
                        Top = Math.Round(bars[obIdx].High, 3),
                        Bottom = Math.Round(bars[obIdx].Low, 3),
                        StartTs = bars[obIdx].Timestamp,
                        EndTs = bars[n - 1].Timestamp,
                        Active = true
                    });
                }
            }
            else if (btmLevel.HasValue && !btmCrossed && close < btmLevel.Value)
            {
                btmCrossed = true;
                var kind = trend == 1 ? "CHoCH" : "BOS";
                trend = -1;
                structures.Add(new StructureLineDto
                {
                    Kind = kind,
                    Bull = false,
                    Level = Math.Round(btmLevel.Value, 3),
                    StartTs = bars[btmIdx].Timestamp,
                    EndTs = bars[i].Timestamp,
                    Scale = scale
                });
                if (obs != null)
                {
                    int obIdx = FindLastOpposingCandle(bars, Math.Max(0, btmIdx), i - 1, wantBearish: false);
                    obs.Add(new ZoneBoxDto
                    {
                        Type = "ob",
                        Bull = false,
                        Top = Math.Round(bars[obIdx].High, 3),
                        Bottom = Math.Round(bars[obIdx].Low, 3),
                        StartTs = bars[obIdx].Timestamp,
                        EndTs = bars[n - 1].Timestamp,
                        Active = true
                    });
                }
            }
        }
    }

    private static int FindLastOpposingCandle(List<OhlcvBarDto> bars, int from, int to, bool wantBearish)
    {
        if (to < from) return from;
        for (int i = to; i >= from; i--)
        {
            if (wantBearish && bars[i].Close < bars[i].Open) return i;
            if (!wantBearish && bars[i].Close > bars[i].Open) return i;
        }
        int best = from;
        for (int i = from + 1; i <= to; i++)
        {
            if (wantBearish && bars[i].Low < bars[best].Low) best = i;
            if (!wantBearish && bars[i].High > bars[best].High) best = i;
        }
        return best;
    }

    private static int FindIndexAtOrAfter(List<OhlcvBarDto> bars, long ts)
    {
        int lo = 0, hi = bars.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (bars[mid].Timestamp < ts) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static bool IsValidPx(double v) => double.IsFinite(v) && v > 0;
}
