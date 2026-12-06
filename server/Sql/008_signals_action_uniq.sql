-- 信号表升级为「动作分类信号流」+ 去重唯一键。
-- 背景：强客户端把 进场/加仓/移动止损/止损/平仓 等每个交易动作都上报为信号，
--       既用于 Web「信号历史」展示，也作为后续瘦客户端按余额/保证金等比例跟单的数据底座。
-- ① 新增列：
--    action     动作分类(entry/add/trail_stop/stop_loss/close/dt_sell/dt_buy...)
--    qty        源端股数（执行时填，纯信号留 0）
--    qty_ratio  等比例：开仓/加仓=占源账户资金比例；离场=平掉持仓比例（跟单端按本端资金缩放）
--    base_total 信号时源账户总资产
--    base_avail 信号时源账户可用/保证金
-- ② 去重：同 (client_id, symbol, bar_time, action) 仅保留 id 最大一行（客户端可重复全量上报时间线，幂等）。
-- ③ 唯一键 uniq_signal 保证幂等入库（SaveSignalsAsync 改 ON DUPLICATE KEY UPDATE）。
ALTER TABLE signals
  ADD COLUMN action     VARCHAR(16)   NOT NULL DEFAULT '' AFTER side,
  ADD COLUMN qty        INT           NOT NULL DEFAULT 0   AFTER atr,
  ADD COLUMN qty_ratio  DECIMAL(9,6)  NULL                 AFTER qty,
  ADD COLUMN base_total DECIMAL(18,3) NULL                 AFTER qty_ratio,
  ADD COLUMN base_avail DECIMAL(18,3) NULL                 AFTER base_total;

DELETE a FROM signals a
  JOIN signals b
    ON a.client_id = b.client_id AND a.symbol = b.symbol
   AND a.bar_time = b.bar_time AND a.action = b.action AND a.id < b.id;

ALTER TABLE signals ADD UNIQUE KEY uniq_signal (client_id, symbol, bar_time, action);
