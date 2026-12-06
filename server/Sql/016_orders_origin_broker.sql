-- orders.origin 枚举扩展：纳入 'broker'（券商真实成交回报）。
-- 背景：强客户端现回报券商 DEAL（get_trade_detail_data/get_history_trade_detail_data）
--       作为权威成交记录——带真实 fill_price/fill_volume/fill_time/fee，order_ref='BK-'+成交号。
--       这修复「个股已平仓盈亏显示 0」：先于服务端追踪期买入/人工持仓的票，回填买入腿后
--       FIFO 才配得出回合。origin 不含 'broker' 时严格模式整批插入失败 → 必须先扩枚举。
-- 报表 FIFO（ReadRepository.OrdersForReportAsync）对「有 broker 行的客户端」只取 broker 行
--       （权威真实成交），无 broker 行的旧客户端回退 self/follow/daily_t，避免买入腿重复计算。
ALTER TABLE orders
  MODIFY origin ENUM('self','follow','daily_t','broker') NOT NULL DEFAULT 'self';
