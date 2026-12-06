-- 续195：单股回测（按起止日期）——结果独立存储，不混入实盘 signals 表。
-- backtest_runs：一次回测任务（服务端预建 run_id 权威可关联；status 供 WEB 轮询）。
-- backtest_signals：该 run 的信号时间线（虚拟回放产出）；UNIQUE(run_id,seq,action) 保证客户端重投/分片重分配幂等。
CREATE TABLE IF NOT EXISTS backtest_runs (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  run_id      VARCHAR(32)  NOT NULL,                 -- 服务端生成 bt_<guid16>
  symbol      VARCHAR(16)  NOT NULL,
  name        VARCHAR(64)  NULL,
  start_date  INT          NOT NULL,                 -- YYYYMMDD
  end_date    INT          NOT NULL,                 -- YYYYMMDD
  status      VARCHAR(16)  NOT NULL DEFAULT 'pending',-- pending|running|done|failed|timeout
  client_id   VARCHAR(64)  NULL,                     -- 实际计算的客户端
  job_id      VARCHAR(32)  NULL,                     -- 多股分流任务归属（特性3）
  summary     JSON         NULL,                     -- 回合盈亏汇总
  error       VARCHAR(255) NULL,
  created_by  VARCHAR(64)  NULL,
  created_at  BIGINT       NOT NULL,
  updated_at  BIGINT       NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_bt_run (run_id),
  KEY idx_bt_status (status),
  KEY idx_bt_symbol (symbol),
  KEY idx_bt_job (job_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS backtest_signals (
  id         BIGINT        NOT NULL AUTO_INCREMENT,
  run_id     VARCHAR(32)   NOT NULL,
  seq        INT           NOT NULL,                 -- 回放内排序（bar_index）
  action     VARCHAR(16)   NOT NULL,                 -- entry/add/close/stop_loss/trail_stop/take_profit
  reason     VARCHAR(64)   NOT NULL DEFAULT '',
  bar_time   BIGINT        NOT NULL,                 -- YYYYMMDDHHMMSS
  price      DECIMAL(18,3) NULL,
  sl         DECIMAL(18,3) NULL,
  qty        INT           NOT NULL DEFAULT 0,       -- 名义股数（100 手基准）
  fraction   DECIMAL(9,6)  NULL,                     -- 平仓比例
  round_pnl  DECIMAL(18,3) NULL,                     -- 平仓行的回合已实现盈亏，入场行为 NULL
  PRIMARY KEY (id),
  UNIQUE KEY uq_bt_sig (run_id, seq, action),
  KEY idx_bt_sig_run (run_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
