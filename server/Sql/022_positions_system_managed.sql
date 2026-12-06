-- 持仓表新增「系统管理」列：true=策略(系统)买入、自带自动止损管理；false=人工买入(可选「接管止损」)。
-- 由客户端按策略重放判定(券商持有但策略重放空仓=人工)上报。WEB 持仓管理据此决定「接管止损」开关是否可改。
ALTER TABLE positions ADD COLUMN system_managed TINYINT(1) NOT NULL DEFAULT 0 AFTER open_date;
