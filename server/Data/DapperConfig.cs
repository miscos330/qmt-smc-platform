using Dapper;

namespace XbyFund.Data;

/// <summary>Dapper 全局配置：列名 snake_case ↔ 属性 PascalCase 匹配。启动时调用一次。</summary>
public static class DapperConfig
{
    private static bool _done;

    public static void Configure()
    {
        if (_done) return;
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        _done = true;
    }
}
