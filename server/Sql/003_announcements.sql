-- 公告系统。幂等。
CREATE TABLE IF NOT EXISTS announcements (
  id         BIGINT       NOT NULL AUTO_INCREMENT,
  title      VARCHAR(200) NOT NULL,
  content    TEXT         NULL,
  popup      TINYINT      NOT NULL DEFAULT 0,   -- 是否登录弹窗
  enabled    TINYINT      NOT NULL DEFAULT 1,   -- 是否启用(对用户可见)
  created_by VARCHAR(64)  NULL,
  created_at BIGINT       NOT NULL,
  updated_at BIGINT       NOT NULL,
  PRIMARY KEY (id),
  KEY idx_ann_enabled (enabled, id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
