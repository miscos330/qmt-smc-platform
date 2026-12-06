-- XBYFUND-A 数据库初始化脚本 v1（幂等：全部 IF NOT EXISTS）
-- 字符集 utf8mb4；金额 DECIMAL(18,2)；比率 DECIMAL(12,6)；时间戳 BIGINT(Unix ms)。
-- 由 DatabaseInitializer 在切到 XBYFUND 库后执行。

-- 迁移版本表
CREATE TABLE IF NOT EXISTS schema_migrations (
  version     VARCHAR(64)  NOT NULL,
  applied_at  BIGINT       NOT NULL,
  PRIMARY KEY (version)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 用户（admin + customer；双密码/账号/到期/冻结，见需求 §2.7/§6.4）
CREATE TABLE IF NOT EXISTS users (
  id                     BIGINT       NOT NULL AUTO_INCREMENT,
  username               VARCHAR(64)  NOT NULL,
  role                   ENUM('admin','customer') NOT NULL,
  display_name           VARCHAR(128) NULL,
  web_password_hash      VARCHAR(255) NOT NULL,
  account                VARCHAR(64)  NULL,            -- 交易账号，仅 customer
  trading_password_hash  VARCHAR(255) NULL,            -- 交易密码哈希，仅 customer
  expire_at              DATETIME     NULL,            -- NULL=不限制
  status                 ENUM('active','frozen','expired','disabled') NOT NULL DEFAULT 'active',
  enabled                TINYINT      NOT NULL DEFAULT 1,
  created_at             BIGINT       NOT NULL,
  created_by             VARCHAR(64)  NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_users_username (username),
  UNIQUE KEY uk_users_account (account)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 客户端（运行实例，按 account 关联 customer 用户，见 §6.1）
CREATE TABLE IF NOT EXISTS clients (
  client_id        VARCHAR(64)  NOT NULL,
  account          VARCHAR(64)  NOT NULL,
  name             VARCHAR(128) NULL,
  client_type      ENUM('autonomous','follower') NOT NULL DEFAULT 'autonomous',
  account_masked   VARCHAR(64)  NULL,
  client_version   VARCHAR(32)  NULL,
  host_info        VARCHAR(128) NULL,
  authorized       TINYINT      NOT NULL DEFAULT 0,    -- admin 显式授权下单
  status           ENUM('online','offline','disabled') NOT NULL DEFAULT 'offline',
  last_seen        BIGINT       NULL,
  created_at       BIGINT       NOT NULL,
  PRIMARY KEY (client_id),
  KEY idx_clients_account (account)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 客户端配置（权威源，1:1，见 §6.2）
CREATE TABLE IF NOT EXISTS client_config (
  client_id        VARCHAR(64)  NOT NULL,
  running          TINYINT      NOT NULL DEFAULT 0,
  capital_limit    DECIMAL(18,2) NOT NULL DEFAULT 0,
  per_stock_limit  DECIMAL(18,2) NOT NULL DEFAULT 0,
  no_order_after   VARCHAR(8)   NOT NULL DEFAULT '14:55',
  offline_policy   VARCHAR(32)  NOT NULL DEFAULT 'keep_until_close',
  stock_pool       JSON         NULL,
  strategy_params  JSON         NULL,
  config_version   INT          NOT NULL DEFAULT 1,
  updated_at       BIGINT       NOT NULL,
  updated_by       VARCHAR(64)  NULL,
  PRIMARY KEY (client_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 指令队列（见 §6.3）
CREATE TABLE IF NOT EXISTS commands (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  client_id   VARCHAR(64)  NOT NULL,
  cmd_id      VARCHAR(64)  NOT NULL,
  type        VARCHAR(48)  NOT NULL,
  payload     JSON         NULL,
  status      ENUM('pending','sent','acked','failed') NOT NULL DEFAULT 'pending',
  created_by  VARCHAR(64)  NULL,
  created_at  BIGINT       NOT NULL,
  acked_at    BIGINT       NULL,
  result      JSON         NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_cmd (client_id, cmd_id),
  KEY idx_cmd_client_status (client_id, status)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 客户↔客户端可见绑定（见 §6.5）
CREATE TABLE IF NOT EXISTS user_client_map (
  user_id    BIGINT      NOT NULL,
  client_id  VARCHAR(64) NOT NULL,
  PRIMARY KEY (user_id, client_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 信号（见 §6.6）
CREATE TABLE IF NOT EXISTS signals (
  id               BIGINT       NOT NULL AUTO_INCREMENT,
  client_id        VARCHAR(64)  NOT NULL,
  bar_time         BIGINT       NOT NULL,
  symbol           VARCHAR(16)  NOT NULL,
  name             VARCHAR(64)  NULL,
  side             VARCHAR(8)   NOT NULL,
  reason           VARCHAR(255) NULL,
  entry            DECIMAL(18,3) NULL,
  sl               DECIMAL(18,3) NULL,
  tp               DECIMAL(18,3) NULL,
  no_tp            TINYINT      NOT NULL DEFAULT 0,
  atr              DECIMAL(18,4) NULL,
  executed         TINYINT      NOT NULL DEFAULT 0,
  blocked_reason   VARCHAR(48)  NULL,
  order_ref        VARCHAR(64)  NULL,
  source_client_id VARCHAR(64)  NULL,
  created_at       BIGINT       NOT NULL,
  PRIMARY KEY (id),
  KEY idx_signals_client_bar (client_id, bar_time)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 扫描快照（每客户端+bar_time 唯一，见 §6.6）
CREATE TABLE IF NOT EXISTS scan_snapshots (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  client_id   VARCHAR(64)  NOT NULL,
  bar_time    BIGINT       NOT NULL,
  scanned     INT          NOT NULL DEFAULT 0,
  hits        INT          NOT NULL DEFAULT 0,
  items       JSON         NULL,
  created_at  BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_scan (client_id, bar_time)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 持仓（每客户端+symbol upsert 最新，见 §6.6）
CREATE TABLE IF NOT EXISTS positions (
  id              BIGINT       NOT NULL AUTO_INCREMENT,
  client_id       VARCHAR(64)  NOT NULL,
  symbol          VARCHAR(16)  NOT NULL,
  name            VARCHAR(64)  NULL,
  volume          INT          NOT NULL DEFAULT 0,
  can_use_volume  INT          NOT NULL DEFAULT 0,
  avg_cost        DECIMAL(18,3) NULL,
  price           DECIMAL(18,3) NULL,
  market_value    DECIMAL(18,2) NULL,
  pnl             DECIMAL(18,2) NULL,
  pnl_pct         DECIMAL(12,6) NULL,
  bar_time        BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_pos (client_id, symbol)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 委托/成交（每客户端+order_ref 唯一，见 §6.6）
CREATE TABLE IF NOT EXISTS orders (
  id           BIGINT       NOT NULL AUTO_INCREMENT,
  client_id    VARCHAR(64)  NOT NULL,
  order_ref    VARCHAR(64)  NOT NULL,
  symbol       VARCHAR(16)  NOT NULL,
  side         VARCHAR(8)   NOT NULL,
  price        DECIMAL(18,3) NULL,
  volume       INT          NOT NULL DEFAULT 0,
  status       VARCHAR(16)  NOT NULL,
  order_time   BIGINT       NULL,
  fill_time    BIGINT       NULL,
  fill_price   DECIMAL(18,3) NULL,
  fill_volume  INT          NOT NULL DEFAULT 0,
  fee          DECIMAL(18,2) NOT NULL DEFAULT 0,
  origin       ENUM('self','follow') NOT NULL DEFAULT 'self',
  created_at   BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_order (client_id, order_ref),
  KEY idx_orders_client_time (client_id, order_time)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 账户快照（净值/盈亏时序，见 §6.6）
CREATE TABLE IF NOT EXISTS account_snapshots (
  id           BIGINT       NOT NULL AUTO_INCREMENT,
  client_id    VARCHAR(64)  NOT NULL,
  total_asset  DECIMAL(18,2) NOT NULL DEFAULT 0,
  available    DECIMAL(18,2) NOT NULL DEFAULT 0,
  market_value DECIMAL(18,2) NOT NULL DEFAULT 0,
  pnl_day      DECIMAL(18,2) NOT NULL DEFAULT 0,
  pnl_total    DECIMAL(18,2) NOT NULL DEFAULT 0,
  bar_time     BIGINT       NOT NULL,
  PRIMARY KEY (id),
  KEY idx_acct_client_bar (client_id, bar_time)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 客户端日志（见 §6.6）
CREATE TABLE IF NOT EXISTS client_logs (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  client_id   VARCHAR(64)  NOT NULL,
  level       VARCHAR(16)  NULL,
  tag         VARCHAR(48)  NULL,
  message     TEXT         NULL,
  ts          BIGINT       NOT NULL,
  PRIMARY KEY (id),
  KEY idx_clog_client_ts (client_id, ts)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 操作审计（所有写操作必记，见 §6.7）
CREATE TABLE IF NOT EXISTS operation_logs (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  user_id     BIGINT       NULL,
  client_id   VARCHAR(64)  NULL,
  action      VARCHAR(64)  NOT NULL,
  detail      JSON         NULL,
  ip          VARCHAR(64)  NULL,
  ts          BIGINT       NOT NULL,
  PRIMARY KEY (id),
  KEY idx_oplog_ts (ts)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
