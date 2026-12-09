-- 031: 选股 T+N 公开验真账本 + A 股收盘情绪快照表（幂等）

CREATE TABLE IF NOT EXISTS stock_pick_outcomes (
  id BIGINT NOT NULL AUTO_INCREMENT,
  discovery_date VARCHAR(16) NOT NULL,
  stock_code VARCHAR(16) NOT NULL,
  stock_name VARCHAR(64) NULL,
  model VARCHAR(64) NULL,
  source VARCHAR(32) NOT NULL DEFAULT 'ai',
  anchor_date VARCHAR(16) NULL,
  entry_open DECIMAL(18, 4) NULL,
  untradable_reason VARCHAR(64) NULL,
  ret_t5 DECIMAL(10, 4) NULL,
  excess_t5 DECIMAL(10, 4) NULL,
  ret_t10 DECIMAL(10, 4) NULL,
  excess_t10 DECIMAL(10, 4) NULL,
  ret_t20 DECIMAL(10, 4) NULL,
  excess_t20 DECIMAL(10, 4) NULL,
  mfe_pct DECIMAL(10, 4) NULL,
  mae_pct DECIMAL(10, 4) NULL,
  evaluated_at BIGINT NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_pick_outcome (discovery_date, stock_code),
  KEY idx_pick_outcome_date (discovery_date),
  KEY idx_pick_outcome_source (source, discovery_date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS market_sentiment_snapshots (
  trade_date VARCHAR(16) NOT NULL,
  definition_version VARCHAR(32) NOT NULL DEFAULT 'v1',
  quality_status VARCHAR(16) NOT NULL DEFAULT 'partial',
  limit_up_count INT NOT NULL DEFAULT 0,
  limit_down_count INT NOT NULL DEFAULT 0,
  broken_limit_up_count INT NOT NULL DEFAULT 0,
  broken_rate_pct DECIMAL(10, 4) NOT NULL DEFAULT 0,
  max_consec_boards INT NOT NULL DEFAULT 0,
  prev_limit_up_premium_pct DECIMAL(10, 4) NULL,
  total_turnover_yi DECIMAL(18, 2) NULL,
  sentiment_score DECIMAL(10, 2) NOT NULL DEFAULT 50,
  regime VARCHAR(32) NOT NULL DEFAULT 'neutral',
  provider_trace_json TEXT NULL,
  completeness_json TEXT NULL,
  created_at BIGINT NOT NULL,
  PRIMARY KEY (trade_date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
