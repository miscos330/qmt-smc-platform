using System.Text.Json;
using System.Text.Json.Nodes;

namespace XbyFund.Data.Services;

/// <summary>
/// 股票池候选「技术验证」回合的内存编排（不落库，符合"暂不做池存储"约束）：
///  1) WEB/WPF 把 DeepSeek 候选代码连同 batch_id 下发给某在线客户端（enqueue 命令）；
///  2) 客户端做日图风控 + MA5&gt;MA200，POST /pool/validation 回报结果；
///  3) 本服务保存最近一批 pending + results，供 WEB/WPF 查看并人工加入池。
/// 进程重启即清空。
/// </summary>
public sealed class PoolValidationService
{
    private readonly object _lock = new();
    private string _batchId = "";
    private string _clientId = "";
    private long _sentTs;
    private long _resultTs;
    private List<string> _candidates = new();
    private JsonArray _results = new();

    public sealed record Snapshot(string BatchId, string ClientId, long SentTs, long ResultTs,
                                  IReadOnlyList<string> Candidates, string ResultsJson);

    /// <summary>登记一次下发（pending）。返回 batchId。</summary>
    public string SetPending(string clientId, IEnumerable<string> codes)
    {
        lock (_lock)
        {
            _batchId = "B" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _clientId = clientId ?? "";
            _candidates = codes?.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList() ?? new();
            _sentTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _resultTs = 0;
            _results = new();
            return _batchId;
        }
    }

    /// <summary>客户端回报结果（results 为数组 JSON）。batchId 不匹配也接收（容错）。</summary>
    public void SetResults(string? batchId, JsonNode? results)
    {
        lock (_lock)
        {
            if (results is JsonArray arr) _results = (JsonArray)arr.DeepClone();
            else _results = new();
            _resultTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    public Snapshot Get()
    {
        lock (_lock)
        {
            return new Snapshot(_batchId, _clientId, _sentTs, _resultTs,
                                _candidates.ToList(), _results.ToJsonString());
        }
    }

    /// <summary>结果中 pass=true 的代码（供"加入通过项"）。</summary>
    public List<string> PassedCodes()
    {
        lock (_lock)
        {
            var outp = new List<string>();
            foreach (var n in _results)
            {
                if (n is null) continue;
                var pass = n["pass"]?.GetValue<bool>() ?? false;
                var sym = n["symbol"]?.GetValue<string>();
                if (pass && !string.IsNullOrWhiteSpace(sym)) outp.Add(sym!);
            }
            return outp;
        }
    }
}
