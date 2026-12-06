-- 策略下单识别 / 回合所有权（取代「有过 entry 信号」这一不可靠代理）。
-- 1) orders 记录每笔策略单的券商订单编号(m_strOrderSysID)，用于核对当日成交历史。
ALTER TABLE orders ADD COLUMN order_sysid VARCHAR(64) NULL AFTER origin;

-- 2) 策略回合表：一只票从策略首次买入(下单/成交 remark='XBY')起，到券商持仓清零止，
--    都视为「策略交易」。期间人工增减仓不改变身份。active=1 表示本回合未结束。
--    order_sysids 累积该回合内策略单的订单编号(JSON 数组文本)。服务端据 active 回合
--    判定 system_managed -> 默认按风控/股票池自动止损，无需人工授权「接管止损」。
CREATE TABLE IF NOT EXISTS strategy_rounds (
  id            BIGINT       NOT NULL AUTO_INCREMENT,
  client_id     VARCHAR(64)  NOT NULL,
  symbol        VARCHAR(16)  NOT NULL,
  round_id      INT          NOT NULL DEFAULT 1,
  opened_ms     BIGINT       NOT NULL,
  closed_ms     BIGINT       NULL,
  active        TINYINT(1)   NOT NULL DEFAULT 1,
  order_sysids  TEXT         NULL,
  updated_ms    BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_round (client_id, symbol, round_id),
  KEY idx_round_active (client_id, symbol, active)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 3) 回填：为「当前持有 + 历史上有过策略侧真实买单(origin=self/daily_t 且未被拒/撤)」的票
--    建一个 active 回合。这能正确识别本功能上线前由策略买入的存量持仓(它们在 orders 里留有
--    策略侧下单记录)，而人工买入的票只有 origin=broker 成交、无策略侧买单 -> 不回填 -> 仍判人工。
--    (实测仅命中 603989.SH 艾华集团=唯一系统买入持仓；000725 京东方等人工票不命中。)
INSERT INTO strategy_rounds (client_id, symbol, round_id, opened_ms, active, order_sysids, updated_ms)
SELECT o.client_id, o.symbol, 1, UNIX_TIMESTAMP()*1000, 1, '[]', UNIX_TIMESTAMP()*1000
FROM (SELECT DISTINCT client_id, symbol FROM orders
      WHERE side='buy' AND origin IN ('self','daily_t')
        AND status NOT IN ('rejected','canceled','cancelled')) o
JOIN positions p ON p.client_id=o.client_id AND p.symbol=o.symbol AND p.volume>0;
