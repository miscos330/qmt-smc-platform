using System.Text.Json;
using Dapper;
using XbyFund.Core.Contracts;

namespace XbyFund.Data.Repositories;

/// <summary>续220 计划任务仓储。客户端上行(UpsertFromClient) + WEB 读取(List) + WEB 操作
/// (添加到价 / 取消 / 确认)。用户操作经 CommandRepository 下发命令给客户端执行，客户端再把
/// 终态镜像回 plans 表。</summary>
public sealed class PlanRepository
{
    private readonly MySqlConnectionFactory _f;
    private readonly CommandRepository _commands;
    public PlanRepository(MySqlConnectionFactory f, CommandRepository commands)
    {
        _f = f; _commands = commands;
    }

    /// <summary>客户端上行：整条计划状态镜像入库（uk_plan 幂等，反复上报只更新可变字段）。</summary>
    public async Task<int> UpsertFromClientAsync(string clientId, PlansReport r, long nowMs)
    {
        if (r?.Plans is null || r.Plans.Count == 0) return 0;
        await using var c = await _f.OpenAsync();
        foreach (var p in r.Plans)
        {
            await c.ExecuteAsync("""
                INSERT INTO plans (client_id, plan_id, symbol, name, side, kind, qty, tier_now,
                                   target, stop, trigger_dir, fvg_source, is_52w, status, source,
                                   note, created_at, updated_at)
                VALUES (@clientId, @PlanId, @Symbol, @Name, @Side, @Kind, @Qty, @TierNow,
                        @Target, @Stop, @TriggerDir, @FvgSource, @Is52w, @Status, @Source,
                        @Note, @CreatedAt, @nowMs)
                ON DUPLICATE KEY UPDATE
                    symbol=VALUES(symbol), name=VALUES(name), side=VALUES(side), kind=VALUES(kind),
                    qty=VALUES(qty), tier_now=VALUES(tier_now), target=VALUES(target), stop=VALUES(stop),
                    trigger_dir=VALUES(trigger_dir), fvg_source=VALUES(fvg_source), is_52w=VALUES(is_52w),
                    status=VALUES(status), source=VALUES(source), note=VALUES(note), updated_at=VALUES(updated_at)
                """, new
            {
                clientId, p.PlanId, p.Symbol, p.Name, p.Side, p.Kind, p.Qty,
                TierNow = p.TierNow, p.Target, p.Stop, TriggerDir = p.TriggerDir,
                FvgSource = p.FvgSource, Is52w = p.Is52w, p.Status, p.Source, p.Note,
                CreatedAt = p.CreatedAt > 0 ? p.CreatedAt : nowMs, nowMs
            });
        }
        return r.Plans.Count;
    }

    /// <summary>WEB 读取：clientId=null → 全部账户（AdminOnly）；否则单客户。默认只看活动
    /// (pending/confirm_wait)；includeDone=true 时也带最近的 filled/cancelled。</summary>
    public async Task<IReadOnlyList<dynamic>> ListAsync(string? clientId, bool includeDone = false, int limit = 500)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT client_id, plan_id, symbol, name, side, kind, qty, tier_now, target, stop,
                   trigger_dir, fvg_source, is_52w, status, source, note, created_at, updated_at
            FROM plans
            WHERE (@clientId IS NULL OR client_id=@clientId)
              AND (@includeDone = 1 OR status IN ('pending','confirm_wait'))
            ORDER BY (status IN ('pending','confirm_wait')) DESC, updated_at DESC
            LIMIT @limit
            """, new { clientId, includeDone = includeDone ? 1 : 0, limit })).AsList();
    }

    /// <summary>WEB 添加到价买卖计划：仅下发 plan_add 命令给客户端（客户端生成 plan_id 并镜像回
    /// 本表）。不预插行 → 避免与客户端镜像重复。</summary>
    public async Task AddUserPlanAsync(string clientId, string symbol, string? name, string side,
        decimal target, string triggerDir, int qty, string? createdBy, long nowMs)
    {
        var payload = JsonSerializer.Serialize(new
        {
            symbol, name, side, target, trigger_dir = triggerDir, qty
        });
        await _commands.EnqueueAsync(clientId, "plan_add", payload, createdBy, nowMs);
    }

    /// <summary>取消：下发 plan_cancel 命令 + 乐观置 cancelled（客户端镜像回确认）。返回是否命中。</summary>
    public async Task<bool> CancelAsync(string planId, string? createdBy, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        var row = await c.QueryFirstOrDefaultAsync<string>(
            "SELECT client_id FROM plans WHERE plan_id=@planId LIMIT 1", new { planId });
        if (row is null) return false;
        await _commands.EnqueueAsync(row, "plan_cancel", JsonSerializer.Serialize(new { plan_id = planId }),
            createdBy, nowMs);
        await c.ExecuteAsync(
            "UPDATE plans SET status='cancelled', updated_at=@nowMs WHERE plan_id=@planId AND status IN ('pending','confirm_wait')",
            new { planId, nowMs });
        return true;
    }

    /// <summary>确认(52周新高无FVG的人工确认)：下发 plan_confirm 命令 → 客户端立即买入并镜像回。</summary>
    public async Task<bool> ConfirmAsync(string planId, string? createdBy, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        var row = await c.QueryFirstOrDefaultAsync<string>(
            "SELECT client_id FROM plans WHERE plan_id=@planId AND status IN ('pending','confirm_wait') LIMIT 1",
            new { planId });
        if (row is null) return false;
        await _commands.EnqueueAsync(row, "plan_confirm", JsonSerializer.Serialize(new { plan_id = planId }),
            createdBy, nowMs);
        return true;
    }
}
