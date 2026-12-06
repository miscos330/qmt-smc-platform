-- 账户快照去重 + 唯一约束。
-- Bug：account_snapshots 旧索引 idx_acct_client_bar 非唯一，SaveAccountAsync 直接 INSERT，
--      同一 (client_id, bar_time) 反复上报（回测每次跑都重发最后一根 bar）会堆出大量同 bar 行；
--      客户列表/汇总查询 LEFT JOIN ... ON bar_time=MAX(bar_time) 便扇出成多行 →
--      单个客户在「在线客户」里被重复显示（密密麻麻），全局总资产 SUM 也被成倍放大。
-- 修复：① 每个 (client_id, bar_time) 仅保留 id 最大的一行；② 索引升级为唯一。
DELETE a FROM account_snapshots a
  JOIN account_snapshots b
    ON a.client_id = b.client_id AND a.bar_time = b.bar_time AND a.id < b.id;

ALTER TABLE account_snapshots DROP INDEX idx_acct_client_bar;
ALTER TABLE account_snapshots ADD UNIQUE KEY idx_acct_client_bar (client_id, bar_time);
