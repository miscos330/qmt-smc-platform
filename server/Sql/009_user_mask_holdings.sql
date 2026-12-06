-- 持仓信息加密（掩码）开关：admin 可对某客户开启，开启后该客户在 Web 看到的
-- 持仓/成交的股票代码=首尾各1位其余*（如 601127->6****7）、名称=仅首字其余*（中国电研->中***）。
-- 用于受托管理账户、不希望客户看到具体持仓的场景。admin 自身始终看真实数据。
ALTER TABLE users ADD COLUMN mask_holdings TINYINT NOT NULL DEFAULT 0;
