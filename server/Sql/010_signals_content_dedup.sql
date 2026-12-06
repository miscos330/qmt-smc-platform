-- 信号去重粒度细化（用户 2026-06-16 定）：
-- 旧：唯一键 (client_id, symbol, bar_time, action) + ON DUPLICATE KEY UPDATE
--     —— 同一 bar 同一动作只保留一行、后到的覆盖更新，导致：
--       · 同一根 bar 上的多种止损（ATR 部分止损 + 结构到价止损）相互覆盖丢失；
--       · 看不到信号的「完整变化过程」（止损位上移等被合并成一行）。
-- 新：只拦截「完全相同内容」的信号——任何字段不同都作为新行保留。
--     去掉过粗的唯一键；写入端改为「内容不存在才插入」
--     (SaveSignalsAsync: INSERT ... WHERE NOT EXISTS，全字段 NULL 安全 <=> 比较)。
-- 幂等：客户端每次全量重报时间线，完全相同的行被 WHERE NOT EXISTS 跳过，不产生重复。
ALTER TABLE signals DROP INDEX uniq_signal;
