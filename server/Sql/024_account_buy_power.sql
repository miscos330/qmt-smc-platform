-- 续192：account_snapshots 增加 buy_power（可用买入资金 = 现金可用 + 融资购买力，客户端 _buy_power 口径）。
-- 供 WEB 人工买入面板显示"当前可用余额"并做"超额提示用最大值"。普通账户 = 现金可用。
ALTER TABLE account_snapshots
  ADD COLUMN buy_power DECIMAL(18,2) NOT NULL DEFAULT 0 AFTER available;
