-- 续220：计划任务(plans) —— 等待条件满足才成交的买/卖计划。
-- 来源：①客户端策略自动产生(5日高位分层建仓的等待腿：日图FVG/1H FVG/MA50 回落买入；
--        52周新高无FVG的「需人工确认」；接管止损人工票的流星线计划卖)；②用户在 WEB
--        「持仓管理」下方添加的到价买卖计划。客户端每 tick 轮询价格/结构条件，成交或取消
--        后把终态回报到这里。WEB 按账户展示，可取消 / 确认(52周新高) / 添加到价计划。
-- kind: dfvg(日图FVG回落) / hfvg(1H FVG回落) / ma50(MA50附近回落) / manual_confirm(需人工确认)
--       / price(到价) / star_sell(流星线计划卖，展示镜像)。
CREATE TABLE IF NOT EXISTS plans (
  id           BIGINT        NOT NULL AUTO_INCREMENT,
  client_id    VARCHAR(64)   NOT NULL,
  plan_id      VARCHAR(48)   NOT NULL,          -- 客户端生成的唯一 id（PL-代码-ts-seq / 到价 web 单）
  symbol       VARCHAR(16)   NULL,
  name         VARCHAR(64)   NULL,
  side         ENUM('buy','sell') NOT NULL DEFAULT 'buy',
  kind         VARCHAR(24)   NOT NULL,          -- dfvg/hfvg/ma50/manual_confirm/price/star_sell
  qty          INT           NULL,              -- 触发时买/卖数量（0=卖全部可用）
  tier_now     DECIMAL(6,4)  NULL,              -- 立即建仓比例（信息展示：已建仓部分）
  target       DECIMAL(12,3) NULL,              -- 触发价（回落到此价 / 到价目标）
  stop         DECIMAL(12,3) NULL,              -- 跌破放弃价
  trigger_dir  VARCHAR(4)    NULL,              -- le / ge（到价方向）
  fvg_source   VARCHAR(8)    NULL,              -- day / 1h / ma50
  is_52w       TINYINT(1)    NOT NULL DEFAULT 0,
  status       VARCHAR(16)   NOT NULL DEFAULT 'pending',  -- pending/confirm_wait/filled/cancelled
  source       VARCHAR(8)    NOT NULL DEFAULT 'auto',     -- auto/user
  note         VARCHAR(255)  NULL,
  created_by   VARCHAR(64)   NULL,
  created_at   BIGINT        NULL,
  updated_at   BIGINT        NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uk_plan (client_id, plan_id),
  KEY idx_plan_client_status (client_id, status)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
