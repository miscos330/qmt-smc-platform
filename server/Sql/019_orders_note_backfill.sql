-- 019: 回填「策略动机」——为已执行但 note 为空的历史订单补动机（用户要求）。
-- 来源 signals 表(action/reason)：按 client+symbol+side 取时间最接近的一条信号，
-- 拼成 noteCn 可渲染的键（买→entry:reason、卖→exit:reason）。best-effort，匹配不到留空。
-- 仅跑一次（记入 schema_migrations）。broker 行=真实成交不需动机；daily_t 单独标。

-- 自动做T的历史单：直接按方向标注
UPDATE orders SET note = CONCAT('dayt:', side)
WHERE note IS NULL AND origin = 'daily_t' AND side IN ('buy','sell');

-- 策略/跟随历史单：就近匹配 signals 的 reason/action
UPDATE orders o
JOIN (
  SELECT o2.id AS oid,
    (SELECT CONCAT(IF(o2.side = 'buy', 'entry:', 'exit:'),
                   COALESCE(NULLIF(s.reason, ''), s.action))
     FROM signals s
     WHERE s.client_id = o2.client_id
       AND s.symbol = o2.symbol
       AND s.side = o2.side
       AND s.action NOT IN ('dt_sell','dt_buy')   -- 排除做T影子信号(纯统计,会误标真实策略单为daily_t)
     ORDER BY ABS(s.bar_time - COALESCE(o2.order_time, o2.created_at))
     LIMIT 1) AS note_key
  FROM orders o2
  WHERE o2.note IS NULL
    AND o2.side IN ('buy','sell')
    AND o2.origin NOT IN ('broker','daily_t')
) j ON j.oid = o.id
SET o.note = j.note_key
WHERE j.note_key IS NOT NULL;
