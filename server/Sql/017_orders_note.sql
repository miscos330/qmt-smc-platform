-- orders 加 note 列：记录「出了信号但未成交」的失败原因（已持仓/资金不足/过截止/实盘门未开等）。
-- 客户端把未执行的入场信号作为 status='rejected'（不计入 P&L）的买单回报，note 写中文原因，
-- WEB 买卖记录即可显示「买入 / 失败 / 备注=原因」，便于操作员排查为何 WEB 有信号却没下单。
ALTER TABLE orders
  ADD COLUMN note VARCHAR(255) NULL AFTER origin;
