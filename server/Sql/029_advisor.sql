-- 续212：投资顾问(advisor)角色。管理员创建顾问 + 分配可查看的客户；顾问只读查看被分配客户的
-- 首页(聚合总值/盈利 + 每客户盈利)与报表(全套指标，聚合到授权客户范围)。
-- 强隐私：只显示客户「显示名」(隐藏账号/真实姓名)、个股名称脱敏(*)、不显示成本价/持仓数量/市值/仓位分配，
-- 顾问只了解盈利情况。纯只读，无任何下单能力。客户端零改动。

-- 1) role 扩枚举（对现有 admin/customer/operator 行无损）
ALTER TABLE users MODIFY role ENUM('admin','customer','operator','advisor') NOT NULL;

-- 2) 顾问 ↔ 可查看客户账户（多客户）
CREATE TABLE IF NOT EXISTS advisor_clients (
  id           BIGINT      NOT NULL AUTO_INCREMENT,
  advisor_id   BIGINT      NOT NULL,
  account      VARCHAR(64) NOT NULL,           -- clients.account（该账户数据可被此顾问查看）
  created_at   BIGINT      NOT NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_adv_acct (advisor_id, account),
  KEY idx_adv (advisor_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
