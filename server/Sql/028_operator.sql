-- 续197：日内T操作员角色。管理员创建操作员账户 + 分配可操作账户 + 设做T比例（默认20%）；
-- 操作员手机面板对持仓做 T卖/T买（先卖后买，每股每账户每天一轮），按买卖差价算业绩。
-- 客户端零改动（复用 manual_order shares 模式追对手价成交）。

-- 1) role 扩枚举（对现有 admin/customer 行无损）
ALTER TABLE users MODIFY role ENUM('admin','customer','operator') NOT NULL;

-- 2) 操作员 ↔ 可操作账户（多账户）
CREATE TABLE IF NOT EXISTS operator_accounts (
  id           BIGINT      NOT NULL AUTO_INCREMENT,
  operator_id  BIGINT      NOT NULL,
  account      VARCHAR(64) NOT NULL,           -- clients.account（该账户的持仓可被此操作员做T）
  created_at   BIGINT      NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_op_acct (operator_id, account),
  KEY idx_op (operator_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 3) 每操作员做T设置
CREATE TABLE IF NOT EXISTS operator_settings (
  operator_id  BIGINT        NOT NULL,
  dayt_ratio   DECIMAL(5,2)  NOT NULL DEFAULT 20.0,   -- 做T持仓比例%（默认20）
  enabled      TINYINT       NOT NULL DEFAULT 1,
  updated_at   BIGINT        NOT NULL,
  PRIMARY KEY (operator_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 4) 操作员做T回合记录（业绩来源）
CREATE TABLE IF NOT EXISTS operator_dayt (
  id          BIGINT        NOT NULL AUTO_INCREMENT,
  operator_id BIGINT        NOT NULL,
  account     VARCHAR(64)   NOT NULL,
  symbol      VARCHAR(16)   NOT NULL,
  name        VARCHAR(64)   NULL,
  sell_time   BIGINT        NOT NULL,
  sell_price  DECIMAL(18,3) NOT NULL,
  sell_qty    INT           NOT NULL,
  buy_time    BIGINT        NULL,
  buy_price   DECIMAL(18,3) NULL,
  pnl         DECIMAL(18,2) NULL,               -- (卖价-买价)*量
  status      ENUM('pending','done') NOT NULL DEFAULT 'pending',
  trade_date  VARCHAR(10)   NOT NULL,           -- yyyy-MM-dd（判当天先卖后买 / 每日一轮）
  created_at  BIGINT        NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_round (operator_id, account, symbol, trade_date),   -- 每股每账户每天一轮
  KEY idx_op_date (operator_id, trade_date),
  KEY idx_acct_sym (account, symbol)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
