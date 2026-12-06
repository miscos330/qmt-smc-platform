-- 持仓表新增「开仓日期」列（YYYYMMDD，客户端从券商 m_strOpenDate 上报）。
-- 用于「分析持仓」导出持仓天数(= 今日 - 开仓日)。
ALTER TABLE positions ADD COLUMN open_date VARCHAR(16) NULL AFTER day_pnl;
