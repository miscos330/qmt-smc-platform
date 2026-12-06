-- 续196：板块本地数据库化 + 潜在板块扫描。板块定义以 DeepSeek 传回为准（非 QMT 传统板块）。
-- sector_stocks：板块→股票 规范库（可按板块查股票）；每日选股 board(source=daily) 与潜在扫描(source=potential)
--   都写入，UNIQUE(sector,stock_code) 重复出现累计 hit_count + 刷新 last_date。
-- sector_scans：潜在板块扫描的详细记录（当日覆盖幂等，供审计/查询）。
CREATE TABLE IF NOT EXISTS sector_stocks (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  sector      VARCHAR(64)  NOT NULL,                 -- DeepSeek 定义的板块名
  stock_code  VARCHAR(16)  NOT NULL,                 -- 规范化代码 600000.SH
  stock_name  VARCHAR(64)  NULL,
  source      VARCHAR(16)  NOT NULL DEFAULT 'daily', -- daily=每日选股板块 / potential=潜在扫描
  is_rep      TINYINT      NOT NULL DEFAULT 0,       -- 潜在扫描代表股
  first_date  VARCHAR(10)  NULL,                     -- 首次出现 yyyy-MM-dd
  last_date   VARCHAR(10)  NULL,                     -- 最近出现
  hit_count   INT          NOT NULL DEFAULT 1,       -- 累计出现次数
  created_at  BIGINT       NOT NULL,
  updated_at  BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_sector_code (sector, stock_code),
  KEY idx_sec_sector (sector),
  KEY idx_sec_code (stock_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS sector_scans (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  scan_date   VARCHAR(10)  NOT NULL,                 -- yyyy-MM-dd
  sector      VARCHAR(64)  NOT NULL,
  stock_code  VARCHAR(16)  NOT NULL,
  stock_name  VARCHAR(64)  NULL,
  is_rep      TINYINT      NOT NULL DEFAULT 1,
  rank_no     TINYINT      NOT NULL DEFAULT 0,       -- 代表股序 1..3
  model       VARCHAR(48)  NULL,
  created_at  BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_scan_date_sector_code (scan_date, sector, stock_code),
  KEY idx_scan_date (scan_date),
  KEY idx_scan_sector (sector)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
