-- 客户端连接事件日志（运行日志：连接/断开/注册/授权）。幂等。
CREATE TABLE IF NOT EXISTS connection_events (
  id         BIGINT       NOT NULL AUTO_INCREMENT,
  client_id  VARCHAR(64)  NOT NULL,
  account    VARCHAR(64)  NULL,
  name       VARCHAR(128) NULL,             -- 客户显示名（写入时快照，便于历史查看）
  event      VARCHAR(32)  NOT NULL,         -- connect | disconnect | register | authorize | revoke
  detail     JSON         NULL,             -- 附加信息（版本/主机/原因等）
  ip         VARCHAR(64)  NULL,
  ts         BIGINT       NOT NULL,         -- Unix 毫秒
  PRIMARY KEY (id),
  KEY idx_conn_ts (ts),
  KEY idx_conn_client_ts (client_id, ts)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
