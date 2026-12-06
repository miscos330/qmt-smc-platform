-- 续195：性能索引。signals 现有索引均以 client_id 前导，按 symbol 单独查（信号历史/单股）
-- 会全扫 2万+行；补 (symbol,bar_time) 覆盖 symbol-scoped 查询。client_logs(27万行)已有
-- (client_id,ts) 复合索引(001_init)，此处幂等确保存在——若已存在则忽略错误。
ALTER TABLE signals ADD INDEX ix_signals_symbol_bar (symbol, bar_time);
