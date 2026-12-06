-- 续26补3：修「完全相同信号被大量重复入库」(实测 67 条一模一样的 state_bear)。
-- 续23 的 WHERE NOT EXISTS 全字段比较有缺陷：entry/sl/tp 是 DECIMAL(18,3)，入库会
-- 四舍五入(122.16700001->122.167)，而客户端每次重报传全精度浮点 -> `entry <=> @Entry`
-- 拿「已舍入的库值」比「全精度入参」永不相等 -> NOT EXISTS 永远成立 -> 每次扫描都插一条。
-- 修法：改回 UNIQUE KEY 去重，键用 (client_id, symbol, bar_time, action, reason)——全是精确
-- 值(整数/字符串)，不含易失精度的 DECIMAL；MySQL 按库内值比较，稳定幂等。
-- 同 bar 不同 reason(ATR止损 vs 到价止损)、不同 bar 的止损上移 因键不同而各自保留(完整变化过程)；
-- 完全相同(同 bar+动作+reason)的只留一条。SaveSignalsAsync 配合改回 ON DUPLICATE KEY UPDATE。
UPDATE signals SET reason='' WHERE reason IS NULL;
ALTER TABLE signals MODIFY reason VARCHAR(255) NOT NULL DEFAULT '';
-- 先按新键去重历史数据(保留 id 最大一行)，否则加唯一键会失败
DELETE a FROM signals a
  JOIN signals b
    ON a.client_id = b.client_id AND a.symbol = b.symbol
   AND a.bar_time = b.bar_time AND a.action = b.action AND a.reason = b.reason
   AND a.id < b.id;
ALTER TABLE signals ADD UNIQUE KEY uniq_signal3 (client_id, symbol, bar_time, action, reason(64));
