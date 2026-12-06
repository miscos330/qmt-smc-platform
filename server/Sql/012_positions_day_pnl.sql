-- 持仓表新增「当日盈亏」列（当日 = (现价 - 昨收) * 持仓量，客户端计算后上报）。
ALTER TABLE positions ADD COLUMN day_pnl DECIMAL(18,2) NULL AFTER pnl_pct;
