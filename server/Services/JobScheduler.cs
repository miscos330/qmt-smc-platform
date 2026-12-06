using System.Collections.Concurrent;
using System.Text.Json;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// 自适应多客户端分流（续199，暂缓部署待 N≥2 客户端真机验证）。把一批账号无关的只读计算
/// （首个消费者=多股回测）按【分发时实时的在线+授权客户端数 N】切成 N 片，每片下发一个客户端；
/// N==1 时退化为单客户端逐股，与现行为一致（零回归）。客户端做完回投（回测走 /backtest/result，
/// 分片完成回 /job/shard_done）。掉线重分配采用「轮询状态时惰性检查」：某片 owner 心跳超时且
/// 未完成 → 改派另一在线客户端重投（run_id 幂等 + backtest_signals 唯一键消双投）。
/// 进程重启清空内存 job；已落库的 backtest_runs 仍在。
/// </summary>
public sealed class JobScheduler
{
    private readonly ReadRepository _read;
    private readonly CommandRepository _commands;
    private readonly BacktestRepository _backtest;
    private readonly SymbolResolver _resolver;

    public JobScheduler(ReadRepository read, CommandRepository commands,
        BacktestRepository backtest, SymbolResolver resolver)
    { _read = read; _commands = commands; _backtest = backtest; _resolver = resolver; }

    public sealed class Shard
    {
        public string ShardId = "";
        public string ClientId = "";
        public List<(string RunId, string Symbol)> Items = new();
        public string Status = "sent";      // sent | done | reassigned
        public long SentTs;
    }
    public sealed class Job
    {
        public string JobId = "";
        public string Kind = "backtest";
        public int StartDate;
        public int EndDate;
        public long CreatedTs;
        public List<Shard> Shards = new();
    }

    private readonly ConcurrentDictionary<string, Job> _jobs = new();
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private const long StaleMs = 90_000;   // owner 心跳超时判定（与在线判定一致量级）

    /// <summary>发起多股分流回测。返回 (jobId, dispatched shards, 0=无在线客户端)。</summary>
    public async Task<(string JobId, int Shards, string? Msg)> StartBacktestAsync(
        IEnumerable<string> symbols, int startDate, int endDate, string createdBy)
    {
        // 1) 规范化+去重代码
        var syms = new List<string>();
        foreach (var raw in symbols ?? Enumerable.Empty<string>())
        {
            var s = (raw ?? "").Trim().ToUpperInvariant();
            if (s.Length == 0) continue;
            if (!s.Contains('.'))
            {
                var rr = await _resolver.ResolveAsync(s);
                if (rr.Ok) s = rr.Symbol; else { var ex = Guess(s); if (ex == null) continue; s += "." + ex; }
            }
            if (!syms.Contains(s)) syms.Add(s);
        }
        if (syms.Count == 0) return ("", 0, "无有效代码");

        // 2) 分发时实时算 N=在线+授权客户端（自适应）
        var clients = await OnlineClientsAsync();
        if (clients.Count == 0) return ("", 0, "无在线客户端");

        var jobId = "job_" + Guid.NewGuid().ToString("N")[..12];
        long ts = Now();
        // 3) 每股预建 backtest_runs（run_id 服务端权威）
        var runOf = new Dictionary<string, string>();
        foreach (var s in syms)
        {
            var runId = "bt_" + Guid.NewGuid().ToString("N")[..16];
            string? name = null; try { var rr = await _resolver.ResolveAsync(s.Split('.')[0]); if (rr.Ok) name = rr.Name; } catch { }
            await _backtest.CreateRunAsync(runId, s, name, startDate, endDate, createdBy, null, jobId, ts);
            runOf[s] = runId;
        }
        // 4) 切 N 片（轮询分配，均衡）
        int n = Math.Min(clients.Count, syms.Count);
        var buckets = new List<string>[n];
        for (int i = 0; i < n; i++) buckets[i] = new List<string>();
        for (int i = 0; i < syms.Count; i++) buckets[i % n].Add(syms[i]);

        var job = new Job { JobId = jobId, Kind = "backtest", StartDate = startDate, EndDate = endDate, CreatedTs = ts };
        for (int i = 0; i < n; i++)
        {
            var shard = new Shard { ShardId = "s" + i, ClientId = clients[i], SentTs = ts,
                Items = buckets[i].Select(s => (runOf[s], s)).ToList() };
            job.Shards.Add(shard);
            await EnqueueShardAsync(shard, startDate, endDate, jobId, createdBy);
        }
        _jobs[jobId] = job;
        return (jobId, n, null);
    }

    public void MarkShardDone(string jobId, string shardId)
    {
        if (_jobs.TryGetValue(jobId, out var job))
            lock (job)
                foreach (var s in job.Shards)
                    if (s.ShardId == shardId && s.Status != "done") { s.Status = "done"; break; }
    }

    /// <summary>轮询状态 + 惰性掉线重分配。返回分片进度 + 每股 run 状态。</summary>
    public async Task<object?> StatusAsync(string jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var job)) return null;
        // 惰性重分配：owner 心跳超时且分片未 done → 改派另一在线客户端
        var online = await OnlineClientsAsync();
        var lastSeen = await LastSeenMapAsync();
        long now = Now();
        List<Shard> toReassign = new();
        lock (job)
            foreach (var s in job.Shards)
                if (s.Status == "sent" && (!lastSeen.TryGetValue(s.ClientId, out var ls) || now - ls > StaleMs))
                    toReassign.Add(s);
        foreach (var s in toReassign)
        {
            var alt = online.FirstOrDefault(c => c != s.ClientId) ?? online.FirstOrDefault();
            if (alt == null) continue;
            s.ClientId = alt; s.SentTs = now; s.Status = "sent";   // 同 shard_id/run_id 重投（幂等）
            await EnqueueShardAsync(s, job.StartDate, job.EndDate, jobId, "reassign");
        }
        var runs = await _backtest.ListRunsAsync(1000, null, jobId);
        int done = runs.Count(r => r.Status == "done");
        return new
        {
            job_id = jobId, kind = job.Kind, shards = job.Shards.Count,
            shard_status = job.Shards.Select(s => new { s.ShardId, s.ClientId, s.Status, items = s.Items.Count }),
            symbols = runs.Count, done, runs
        };
    }

    private async Task EnqueueShardAsync(Shard shard, int start, int end, string jobId, string by)
    {
        var items = shard.Items.Select(it => new { run_id = it.RunId, symbol = it.Symbol, start_date = start, end_date = end });
        var payload = JsonSerializer.Serialize(new { job_id = jobId, shard_id = shard.ShardId, items });
        await _commands.EnqueueAsync(shard.ClientId, "backtest_shard", payload, "job:" + by, Now());
    }

    private async Task<List<string>> OnlineClientsAsync()
    {
        var outp = new List<string>();
        foreach (var r in await _read.ClientRowsAsync())
        {
            var d = (IDictionary<string, object>)r;
            if ((d.TryGetValue("status", out var st) ? st?.ToString() : null) != "online") continue;
            var auth = d.TryGetValue("authorized", out var a) && a != null && Convert.ToInt32(a) != 0;
            var id = d.TryGetValue("client_id", out var cv) ? cv?.ToString() ?? "" : "";
            if (auth && id.Length > 0) outp.Add(id);
        }
        // 无授权在线端时退回任意在线端（回测账号无关）
        if (outp.Count == 0)
            foreach (var r in await _read.ClientRowsAsync())
            {
                var d = (IDictionary<string, object>)r;
                if ((d.TryGetValue("status", out var st) ? st?.ToString() : null) == "online")
                { var id = d.TryGetValue("client_id", out var cv) ? cv?.ToString() ?? "" : ""; if (id.Length > 0) outp.Add(id); }
            }
        return outp.Distinct().ToList();
    }

    private async Task<Dictionary<string, long>> LastSeenMapAsync()
    {
        var map = new Dictionary<string, long>();
        foreach (var r in await _read.ClientRowsAsync())
        {
            var d = (IDictionary<string, object>)r;
            var id = d.TryGetValue("client_id", out var cv) ? cv?.ToString() ?? "" : "";
            if (id.Length == 0) continue;
            long ls = d.TryGetValue("last_seen", out var v) && v != null ? Convert.ToInt64(v) : 0;
            map[id] = ls;
        }
        return map;
    }

    private static string? Guess(string code)
    {
        if (code.Length != 6 || !code.All(char.IsDigit)) return null;
        return code[0] switch { '6' or '5' or '9' => "SH", '0' or '2' or '3' => "SZ", '4' or '8' => "BJ", _ => null };
    }
}
