-- 客户真实姓名（后台管理用；与 display_name 自定义展示名并存）。本迁移仅执行一次。
ALTER TABLE users ADD COLUMN real_name VARCHAR(64) NULL AFTER display_name;
