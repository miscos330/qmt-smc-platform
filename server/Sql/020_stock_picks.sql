-- DeepSeek 每日选股记录：每次「更新股票池」发现的候选入库，供「选股历史」页查看。
-- 字段来源：deepcode 选股结果 TXT 新格式「股票名称|股票代码|板块|概念|理由」(记录以中文逗号分隔)。
-- 旧格式(纯逗号代码)仍兼容，仅 stock_code 有值，其余留空。
CREATE TABLE IF NOT EXISTS stock_picks (
  id             BIGINT       NOT NULL AUTO_INCREMENT,
  discovery_date VARCHAR(10)  NOT NULL,                 -- 选股日期 yyyy-MM-dd
  stock_code     VARCHAR(16)  NOT NULL,                 -- 规范化代码 600000.SH
  stock_name     VARCHAR(64)  NULL,                     -- 股票名称
  board          VARCHAR(64)  NULL,                     -- 板块
  concept        VARCHAR(128) NULL,                     -- 概念
  reason         VARCHAR(512) NULL,                     -- 选入理由
  model          VARCHAR(48)  NULL,                     -- 来源模型 (cli / deepseek-*)
  created_at     BIGINT       NOT NULL,                 -- 入库时间 unix ms
  PRIMARY KEY (id),
  UNIQUE KEY uq_pick_date_code (discovery_date, stock_code),
  KEY idx_pick_date (discovery_date),
  KEY idx_pick_code (stock_code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
