-- 股票池增删记录（入池/移除记录 + 原因）：每次股票池成员变化写一条，供「入池/移除记录」页查看。
-- 来源：① 收盘后自动更新(PoolUpdateOrchestrator) 的 add/remove/cull；② 人工保存全局池时 diff 出的增删。
-- action: add(入池) / remove(出池规则触发) / cull(池满淘汰) / manual_add(人工添加) / manual_remove(人工删除)。
CREATE TABLE IF NOT EXISTS pool_change_log (
  id          BIGINT       NOT NULL AUTO_INCREMENT,
  event_date  VARCHAR(10)  NOT NULL,                 -- 事件日期 yyyy-MM-dd
  symbol      VARCHAR(16)  NOT NULL,                 -- 规范化代码 600000.SH
  name        VARCHAR(64)  NULL,                     -- 股票名称
  action      VARCHAR(16)  NOT NULL,                 -- add/remove/cull/manual_add/manual_remove
  reason      VARCHAR(256) NULL,                     -- 变更原因
  source      VARCHAR(32)  NULL,                     -- auto/manual/holding
  created_at  BIGINT       NOT NULL,                 -- 入库时间 unix ms
  PRIMARY KEY (id),
  KEY idx_pcl_date (event_date),
  KEY idx_pcl_symbol (symbol),
  KEY idx_pcl_action (action)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
