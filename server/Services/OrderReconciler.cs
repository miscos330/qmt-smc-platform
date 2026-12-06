namespace XbyFund.Data.Services;

/// <summary>
/// 纯函数订单三方对账与执行滑点归因器：
/// 将「策略意图单」与「券商真实成交回报」按 (client_id, symbol, side) 在时间窗内贪心匹配，
/// 输出成交匹配率、漏单/幽灵成交清单、平均滑点（元与 bps）及累计手续费。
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
        string Status);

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
        List<OrderLite> OrphanFills);

    public static ReconcileReport Reconcile(IReadOnlyList<OrderLite> orders, long windowMs = 10 * 60 * 1000L)
    {
        var intents = new List<OrderLite>();
        var brokers = new List<OrderLite>();

        foreach (var o in orders)
        {
            var st = (o.Status ?? "").ToLowerInvariant();
            if (st is "canceled" or "cancelled" or "rejected" or "failed") continue;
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
            int bestIdx = -1;
            long bestDt = long.MaxValue;
            for (int j = 0; j < brokers.Count; j++)
            {
                if (usedBroker[j]) continue;
                var b = brokers[j];
                if (!string.Equals(it.ClientId, b.ClientId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(it.Symbol, b.Symbol, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(it.Side, b.Side, StringComparison.OrdinalIgnoreCase)) continue;
                long dt = Math.Abs(b.OrderTime - it.OrderTime);
                if (dt <= windowMs && dt < bestDt)
                {
                    bestDt = dt;
                    bestIdx = j;
                }
            }

            if (bestIdx < 0)
            {
                missing.Add(it);
                continue;
            }

            usedBroker[bestIdx] = true;
            var fill = brokers[bestIdx];
            // Adverse slippage: > 0 means worse than intent price (paid higher on buy / sold lower on sell)
            bool isBuy = string.Equals(it.Side, "buy", StringComparison.OrdinalIgnoreCase);
            double diff = isBuy ? (fill.Price - it.Price) : (it.Price - fill.Price);
            double bps = it.Price > 0 ? (diff / it.Price) * 10_000.0 : 0.0;
            double slipYuan = diff * fill.Volume;
            string pairStatus = fill.Volume == it.Volume ? "matched" : "qty_mismatch";

            sumBps += bps;
            sumSlipYuan += slipYuan;
            sumFee += fill.Fee;
            sumNotional += fill.Price * fill.Volume;

            pairs.Add(new MatchedPair(
                it.ClientName, it.Symbol, string.IsNullOrEmpty(it.Name) ? fill.Name : it.Name,
                it.Side, it.OrderTime, fill.OrderTime, fill.OrderTime - it.OrderTime,
                Math.Round(it.Price, 4), Math.Round(fill.Price, 4),
                it.Volume, fill.Volume,
                Math.Round(bps, 2), Math.Round(slipYuan, 2), Math.Round(fill.Fee, 2),
                pairStatus));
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
            orphans.OrderByDescending(x => x.OrderTime).Take(100).ToList());
    }
}
