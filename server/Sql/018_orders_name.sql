-- orders 加 name 列：买卖记录显示股票中文名（如 000729 燕京啤酒）。
-- 客户端 /orders 回报本就带 name，但 OrderDto/建表无此列被丢弃 → 本迁移补列+落库+查询展示。
ALTER TABLE orders
  ADD COLUMN name VARCHAR(32) NULL AFTER symbol;
