-- 服务端全局设置（接入密钥等）。幂等。
CREATE TABLE IF NOT EXISTS server_settings (
  skey       VARCHAR(64) NOT NULL,
  sval       TEXT        NULL,
  updated_at BIGINT      NOT NULL,
  PRIMARY KEY (skey)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
