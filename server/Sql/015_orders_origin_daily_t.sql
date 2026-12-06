-- orders.origin 枚举扩展：纳入 'daily_t'（自动做T）。
-- 背景：强客户端真实做T成交回报 origin='daily_t'，但 001 建表 origin ENUM('self','follow')
--       不含该值 → MySQL 严格模式下整批 orders 插入失败 / 非严格存空串，买卖记录「来源」无法显示。
-- 做T成功率报表本身走 signals(action dt_sell/dt_buy) 不依赖本列；本迁移仅修复买卖记录落库。
ALTER TABLE orders
  MODIFY origin ENUM('self','follow','daily_t') NOT NULL DEFAULT 'self';
