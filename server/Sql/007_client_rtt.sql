-- 007: 客户端真实往返延迟(ms)。由心跳上报 rtt_ms 写入，"延迟"列改显此值（非心跳陈旧度）。
-- 仅运行一次（schema_migrations 追踪）；同机 127.0.0.1 应为个位数 ms。
ALTER TABLE clients ADD COLUMN last_rtt_ms BIGINT NULL;
