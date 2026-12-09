namespace XbyFund.Data.Services;

/// <summary>
/// 纯函数订单三方对账与执行滑点归因器：
/// 将「策略意图单」与「券商真实成交回报」按 (client_id, symbol, side) 在时间窗内进行一对多聚合匹配
/// （支持大单拆单 _slice_qty 及券商分批部分成交，按成交量加权计算 VWAP 成交均价与滑点 bps），
/// 并默认将国债逆回购（204001/131810 或 XBY_REPO）单列隔离，防止现金管理订单污染股票策略对账与滑点。
/// </summary>
public static class OrderReconciler
{
    public sealed record OrderLite(
        string ClientId,
        string ClientName,
        string Symbol,
        string Name,
        string Side,
        string Origin,
        double Price,
        int Volume,
        double Fee,
        long OrderTime,
        string Status,
        string Note);

    public sealed record MatchedPair(
        string ClientName,
        string Symbol,
        string Name,
        string Side,
        long IntentTime,
        long FillTime,
        long LatencyMs,
        double IntentPrice,
        double FillPrice,
        int IntentQty,
        int FillQty,
        double SlippageBps,
        double SlippageYuan,
        double Fee,
        string Status,
        int FillCount = 1);

    public sealed record ReconcileReport(
        int IntentCount,
        int BrokerCount,
        int MatchedCount,
        int UnmatchedIntents,
        int OrphanBrokerFills,
        double MatchRate,
        double AvgSlippageBps,
        double TotalSlippageYuan,
        double TotalFee,
        double TotalNotional,
        List<MatchedPair> Pairs,
        List<OrderLite> MissingIntents,
        List<OrderLite> OrphanFills,
        int CashMgmtOrders = 0,
        double CashMgmtNotional = 0.0);

    public static bool IsCashManagementOrder(string? symbol, string? note)
    {
        if (!string.IsNullOrWhiteSpace(note) &&
            note.Contains("XBY_REPO", StringComparison.OrdinalIgnoreCase))
            return true;
        var s = (symbol ?? "").Trim().ToUpperInvariant();
        var digits = s.Contains('.') ? s.Split('.')[0] : s;
        return digits.StartsWith("2040", StringComparison.Ordinal) ||
               digits.StartsWith("2041", StringComparison.Ordinal) ||
               digits.StartsWith("1318", StringComparison.Ordinal);
    }

    public static ReconcileReport Reconcile(
        IReadOnlyList<OrderLite> orders,
        long windowMs = 10 * 60 * 1000L,
        bool isolateCashMgmt = true)
    {
        var intents = new List<OrderLite>();
        var brokers = new List<OrderLite>();
        int cashMgmtCount = 0;
        double cashMgmtNotional = 0.0;

        foreach (var o in orders)
        {
            var st = (o.Status ?? "").ToLowerInvariant();
            if (st is "canceled" or "cancelled" or "rejected" or "failed") continue;
            if (isolateCashMgmt && IsCashManagementOrder(o.Symbol, o.Note))
            {
                cashMgmtCount++;
                if (string.Equals(o.Origin, "broker", StringComparison.OrdinalIgnoreCase))
                    cashMgmtNotional += Math.Max(0.0, o.Price * o.Volume);
                continue;
            }
            if (string.Equals(o.Origin, "broker", StringComparison.OrdinalIgnoreCase))
                brokers.Add(o);
            else
                intents.Add(o);
        }

        intents.Sort((a, b) => a.OrderTime.CompareTo(b.OrderTime));
        brokers.Sort((a, b) => a.OrderTime.CompareTo(b.OrderTime));

        var usedBroker = new bool[brokers.Count];
        var pairs = new List<MatchedPair>();
        var missing = new List<OrderLite>();

        double sumBps = 0;
        double sumSlipYuan = 0;
        double sumFee = 0;
        double sumNotional = 0;

        foreach (var it in intents)
        {
            // Collect candidate broker fills within [intent - windowMs, intent + windowMs]
            var cands = new List<(int idx, long dt, OrderLite fill)>();
            for (int j = 0; j < brokers.Count; j++)
            {
                if (usedBroker[j]) continue;
                var b = brokers[j];
                if (!string.Equals(it.ClientId, b.ClientId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(it.Symbol, b.Symbol, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(it.Side, b.Side, StringComparison.OrdinalIgnoreCase)) continue;
                long dt = Math.Abs(b.OrderTime - it.OrderTime);
                if (dt <= windowMs)
                    cands.Add((j, dt, b));
            }

            if (cands.Count == 0)
            {
                missing.Add(it);
                continue;
            }

            // Sort nearest-in-time first, then chronological for deterministic child-fill aggregation
            cands.Sort((a, b) =>
            {
                int cmp = a.dt.CompareTo(b.dt);
                return cmp != 0 ? cmp : a.fill.OrderTime.CompareTo(b.fill.OrderTime);
            });

            // 1-to-many aggregation: attach nearest fill first; if partial (< IntentQty), attach
            // subsequent child fills that do not overshoot IntentQty (avoids stealing a later order's fills).
            var picked = new List<OrderLite>();
            int accumQty = 0;
            foreach (var (idx, _, fill) in cands)
            {
                if (picked.Count == 0)
                {
                    usedBroker[idx] = true;
                    picked.Add(fill);
                    accumQty += fill.Volume;
                    if (it.Volume > 0 && accumQty >= it.Volume)
                        break;
                }
                else if (it.Volume > 0 && accumQty < it.Volume && accumQty + fill.Volume <= it.Volume)
                {
                    usedBroker[idx] = true;
                    picked.Add(fill);
                    accumQty += fill.Volume;
                    if (accumQty >= it.Volume)
                        break;
                }
            }

            double fillNotional = 0.0;
            double fillFee = 0.0;
            long lastFillTime = picked[0].OrderTime;
            string fillName = "";
            foreach (var f in picked)
            {
                fillNotional += f.Price * f.Volume;
                fillFee += f.Fee;
                if (f.OrderTime > lastFillTime) lastFillTime = f.OrderTime;
                if (string.IsNullOrEmpty(fillName) && !string.IsNullOrEmpty(f.Name)) fillName = f.Name;
            }
            double vwapFillPrice = accumQty > 0 ? fillNotional / accumQty : picked[0].Price;

            // Adverse slippage: > 0 means worse than intent price (paid higher on buy / sold lower on sell)
            bool isBuy = string.Equals(it.Side, "buy", StringComparison.OrdinalIgnoreCase);
            double diff = isBuy ? (vwapFillPrice - it.Price) : (it.Price - vwapFillPrice);
            double bps = it.Price > 0 ? (diff / it.Price) * 10_000.0 : 0.0;
            double slipYuan = diff * accumQty;
            string pairStatus = accumQty == it.Volume ? "matched" : "qty_mismatch";

            sumBps += bps;
            sumSlipYuan += slipYuan;
            sumFee += fillFee;
            sumNotional += fillNotional;

            pairs.Add(new MatchedPair(
                it.ClientName, it.Symbol, string.IsNullOrEmpty(it.Name) ? fillName : it.Name,
                it.Side, it.OrderTime, lastFillTime, lastFillTime - it.OrderTime,
                Math.Round(it.Price, 4), Math.Round(vwapFillPrice, 4),
                it.Volume, accumQty,
                Math.Round(bps, 2), Math.Round(slipYuan, 2), Math.Round(fillFee, 2),
                pairStatus,
                picked.Count));
        }

        var orphans = new List<OrderLite>();
        for (int j = 0; j < brokers.Count; j++)
        {
            if (!usedBroker[j])
            {
                orphans.Add(brokers[j]);
                sumFee += brokers[j].Fee;
                sumNotional += brokers[j].Price * brokers[j].Volume;
            }
        }

        double matchRate = intents.Count > 0 ? (double)pairs.Count / intents.Count : 1.0;
        double avgBps = pairs.Count > 0 ? sumBps / pairs.Count : 0.0;

        return new ReconcileReport(
            intents.Count,
            brokers.Count,
            pairs.Count,
            missing.Count,
            orphans.Count,
            Math.Round(matchRate, 4),
            Math.Round(avgBps, 2),
            Math.Round(sumSlipYuan, 2),
            Math.Round(sumFee, 2),
            Math.Round(sumNotional, 2),
            pairs.OrderByDescending(p => p.IntentTime).Take(300).ToList(),
            missing.OrderByDescending(x => x.OrderTime).Take(100).ToList(),
            orphans.OrderByDescending(x => x.OrderTime).Take(100).ToList(),
            cashMgmtCount,
            Math.Round(cashMgmtNotional, 2));
    }
}
