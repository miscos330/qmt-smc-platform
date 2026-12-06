-- 信号表新增「调整前止损价」列：调整止损(trail_stop)时记录原止损，前端显示「原→新」。
ALTER TABLE signals ADD COLUMN prev_sl DECIMAL(18,3) NULL AFTER sl;
