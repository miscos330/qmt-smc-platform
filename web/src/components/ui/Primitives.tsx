import React, { useEffect } from 'react';
import { X, CandlestickChart, Loader2, Inbox } from 'lucide-react';
import { cn } from '@/lib/format';
import { BLOCK_REASON_META, type BlockReasonKey } from '@/lib/signals';
import { useUiStore, type ChartPeriod } from '@/stores/useUiStore';

/* ---------- Button ---------- */
type BtnVariant = 'primary' | 'accent' | 'ghost' | 'secondary' | 'danger' | 'success' | 'warn';
type BtnSize = 'xs' | 'sm' | 'md' | 'lg';

export interface ButtonProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: BtnVariant;
  size?: BtnSize;
  loading?: boolean;
}

const BTN_VARIANT: Record<BtnVariant, string> = {
  primary: 'bg-[var(--info-bg)] text-[var(--info)] border-[var(--info-border)] hover:brightness-110',
  accent: 'bg-[var(--accent)] text-[var(--accent-ink)] border-[var(--accent)] hover:bg-[var(--accent-dim)]',
  secondary: 'bg-[var(--surface-3)] text-[var(--ink)] border-[var(--border)] hover:border-[var(--border-strong)]',
  ghost: 'bg-transparent text-[var(--ink-muted)] border-[var(--border)] hover:bg-[var(--surface-2)] hover:text-[var(--ink)]',
  danger: 'bg-[var(--up-bg)] text-[var(--up)] border-[var(--up-border)] hover:brightness-110',
  success: 'bg-[var(--down-bg)] text-[var(--down)] border-[var(--down-border)] hover:brightness-110',
  warn: 'bg-[var(--warn-bg)] text-[var(--warn)] border-[var(--warn-border)] hover:brightness-110',
};

const BTN_SIZE: Record<BtnSize, string> = {
  xs: 'h-7 px-2.5 text-xs gap-1 rounded-[6px]',
  sm: 'h-8 px-3 text-xs gap-1.5 rounded-[7px]',
  md: 'h-9 px-3.5 text-[13px] gap-1.5 rounded-[8px]',
  lg: 'h-11 px-5 text-sm gap-2 rounded-[10px]',
};

export const Button: React.FC<ButtonProps> = ({
  variant = 'secondary',
  size = 'sm',
  loading = false,
  disabled,
  className,
  children,
  type = 'button',
  ...rest
}) => (
  <button
    type={type}
    disabled={disabled || loading}
    className={cn(
      'inline-flex items-center justify-center font-semibold border transition-all cursor-pointer select-none whitespace-nowrap',
      'active:translate-y-[0.5px] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--accent)]/40',
      'disabled:opacity-45 disabled:cursor-not-allowed disabled:active:translate-y-0',
      BTN_VARIANT[variant],
      BTN_SIZE[size],
      className,
    )}
    {...rest}
  >
    {loading && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
    {children}
  </button>
);

/* ---------- Card ---------- */
export const Card: React.FC<{
  title?: React.ReactNode;
  subtitle?: React.ReactNode;
  actions?: React.ReactNode;
  children: React.ReactNode;
  className?: string;
  bodyClassName?: string;
  noPad?: boolean;
}> = ({ title, subtitle, actions, children, className, bodyClassName, noPad }) => (
  <section
    className={cn(
      'bg-[var(--surface)] border border-[var(--border)] rounded-[12px] shadow-[var(--shadow-sm)] overflow-hidden',
      className,
    )}
  >
    {(title || actions) && (
      <header className="flex items-center justify-between gap-3 px-4 py-2.5 border-b border-[var(--border)] bg-[var(--surface)]/80 flex-wrap">
        <div className="min-w-0">
          {title && <h3 className="text-[13px] font-semibold tracking-tight text-[var(--ink)] flex items-center gap-2">{title}</h3>}
          {subtitle && <p className="text-[11.5px] text-[var(--ink-faint)] mt-0.5 leading-snug">{subtitle}</p>}
        </div>
        {actions && <div className="flex items-center gap-2 flex-wrap">{actions}</div>}
      </header>
    )}
    <div className={cn(!noPad && 'p-[var(--card-pad)]', bodyClassName)}>{children}</div>
  </section>
);

/* ---------- Badge ---------- */
export type BadgeTone = 'neutral' | 'up' | 'down' | 'warn' | 'info' | 'accent';
const BADGE_TONE: Record<BadgeTone, string> = {
  neutral: 'bg-[var(--surface-2)] text-[var(--ink-muted)] border-[var(--border)]',
  up: 'bg-[var(--up-bg)] text-[var(--up)] border-[var(--up-border)]',
  down: 'bg-[var(--down-bg)] text-[var(--down)] border-[var(--down-border)]',
  warn: 'bg-[var(--warn-bg)] text-[var(--warn)] border-[var(--warn-border)]',
  info: 'bg-[var(--info-bg)] text-[var(--info)] border-[var(--info-border)]',
  accent: 'bg-[var(--accent-bg)] text-[var(--accent)] border-[var(--accent)]/35',
};

export const Badge: React.FC<{
  tone?: BadgeTone;
  children: React.ReactNode;
  className?: string;
  title?: string;
}> = ({ tone = 'neutral', children, className, title }) => (
  <span
    title={title}
    className={cn(
      'inline-flex items-center gap-1 px-2 py-[2px] rounded-full text-[11px] font-semibold border whitespace-nowrap leading-tight',
      BADGE_TONE[tone],
      className,
    )}
  >
    {children}
  </span>
);

/* ---------- Signal Interception Reason Chip ---------- */
export const ReasonChip: React.FC<{ reason: BlockReasonKey; compact?: boolean }> = ({ reason, compact }) => {
  const m = BLOCK_REASON_META[reason];
  return (
    <span
      title={m.label}
      style={{ color: m.color, backgroundColor: m.bg, borderColor: m.border }}
      className="inline-flex items-center gap-1 px-1.5 py-[1px] rounded-[5px] text-[10.5px] font-semibold border whitespace-nowrap"
    >
      <span style={{ backgroundColor: m.color }} className="w-1.5 h-1.5 rounded-full shrink-0" />
      {compact ? m.short : m.label}
    </span>
  );
};

/* ---------- Inline SVG Sparkline ---------- */
export const Sparkline: React.FC<{ data: number[]; stroke?: string; height?: number; width?: number }> = ({
  data,
  stroke = 'var(--info-hex)',
  height = 28,
  width = 84,
}) => {
  if (!data || data.length < 2) return null;
  const min = Math.min(...data);
  const max = Math.max(...data);
  const span = max - min || 1;
  const pts = data.map((v, i) => {
    const x = (i / (data.length - 1)) * width;
    const y = height - 3 - ((v - min) / span) * (height - 6);
    return `${x.toFixed(1)},${y.toFixed(1)}`;
  });
  const area = `0,${height} ${pts.join(' ')} ${width},${height}`;
  const gradId = `sp_${Math.abs(Math.round(min * 13 + max * 7 + data.length))}`;
  return (
    <svg width={width} height={height} viewBox={`0 0 ${width} ${height}`} className="shrink-0 overflow-visible" aria-hidden="true">
      <defs>
        <linearGradient id={gradId} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={stroke} stopOpacity="0.28" />
          <stop offset="100%" stopColor={stroke} stopOpacity="0.01" />
        </linearGradient>
      </defs>
      <polygon points={area} fill={`url(#${gradId})`} />
      <polyline points={pts.join(' ')} fill="none" stroke={stroke} strokeWidth="1.75" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
};

/* ---------- Bento KPI Card ---------- */
export const KpiCard: React.FC<{
  label: string;
  value: React.ReactNode;
  sub?: React.ReactNode;
  valueClassName?: string;
  icon?: React.ReactNode;
  spark?: number[];
  sparkColor?: string;
  className?: string;
}> = ({ label, value, sub, valueClassName, icon, spark, sparkColor, className }) => (
  <div
    className={cn(
      'bg-[var(--surface)] border border-[var(--border)] rounded-[12px] px-4 py-3 flex flex-col justify-between gap-1.5 min-w-0',
      'hover:border-[var(--border-strong)] transition-colors',
      className,
    )}
  >
    <div className="flex items-center justify-between gap-2 text-[11.5px] font-medium text-[var(--ink-muted)]">
      <span className="truncate">{label}</span>
      {icon && <span className="text-[var(--ink-faint)] shrink-0">{icon}</span>}
    </div>
    <div className="flex items-end justify-between gap-2 min-w-0">
      <div className="min-w-0">
        <div className={cn('font-num text-[1.35rem] font-bold tracking-tight leading-tight truncate', valueClassName)}>
          {value}
        </div>
        {sub && <div className="font-num text-[11.5px] text-[var(--ink-faint)] mt-0.5 truncate">{sub}</div>}
      </div>
      {spark && spark.length >= 2 && <Sparkline data={spark} stroke={sparkColor} />}
    </div>
  </div>
);

/* ---------- Clickable Symbol Link -> Opens Global KLineChart Drawer ---------- */
export const SymbolLink: React.FC<{
  symbol: string;
  name?: string | null;
  period?: ChartPeriod;
  clientId?: string;
  backtestRunId?: string;
  masked?: boolean;
  showIcon?: boolean;
  className?: string;
}> = ({ symbol, name, period = '60m', clientId, backtestRunId, masked, showIcon = true, className }) => {
  const openChart = useUiStore((s) => s.openChart);
  const isMasked = masked || (symbol || '').includes('*');
  if (isMasked) {
    return (
      <span className={cn('inline-flex items-center gap-1.5 font-num text-[var(--ink)]', className)}>
        <span>{symbol}</span>
        {name && <span className="text-[var(--ink-muted)] font-sans text-xs">{name}</span>}
      </span>
    );
  }
  return (
    <button
      type="button"
      onClick={(e) => {
        e.stopPropagation();
        openChart({ symbol, name: name || undefined, period, clientId, backtestRunId });
      }}
      title={`点击打开 ${symbol} SMC/ICT 交互式 K 线抽屉`}
      className={cn(
        'group inline-flex items-center gap-1.5 text-left cursor-pointer hover:text-[var(--accent)] transition-colors',
        className,
      )}
    >
      <span className="font-num font-semibold underline decoration-dotted decoration-[var(--border-strong)] underline-offset-2 group-hover:decoration-[var(--accent)]">
        {symbol}
      </span>
      {name && <span className="text-[var(--ink-muted)] group-hover:text-[var(--ink)] text-xs truncate max-w-[110px]">{name}</span>}
      {showIcon && (
        <CandlestickChart className="w-3.5 h-3.5 text-[var(--ink-faint)] opacity-0 group-hover:opacity-100 transition-opacity shrink-0" />
      )}
    </button>
  );
};

/* ---------- Accessible Modal ---------- */
export const Modal: React.FC<{
  open: boolean;
  onClose: () => void;
  title: React.ReactNode;
  subtitle?: React.ReactNode;
  widthClass?: string;
  footer?: React.ReactNode;
  children: React.ReactNode;
}> = ({ open, onClose, title, subtitle, widthClass = 'max-w-[560px]', footer, children }) => {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  if (!open) return null;
  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/60 backdrop-blur-[2px]"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
      role="dialog"
      aria-modal="true"
    >
      <div
        className={cn(
          'w-full bg-[var(--surface)] text-[var(--ink)] border border-[var(--border-strong)] rounded-[14px] shadow-[var(--shadow-lg)] flex flex-col max-h-[88vh] overflow-hidden',
          widthClass,
        )}
      >
        <div className="flex items-start justify-between gap-3 px-5 py-3.5 border-b border-[var(--border)] bg-[var(--bg-elevated)]">
          <div className="min-w-0">
            <h4 className="text-sm font-bold text-[var(--ink)] flex items-center gap-2">{title}</h4>
            {subtitle && <p className="text-xs text-[var(--ink-muted)] mt-0.5">{subtitle}</p>}
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="关闭"
            className="p-1 rounded-md text-[var(--ink-muted)] hover:bg-[var(--surface-2)] hover:text-[var(--ink)] cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>
        <div className="p-5 overflow-y-auto flex-1">{children}</div>
        {footer && (
          <div className="flex items-center justify-end gap-2 px-5 py-3 border-t border-[var(--border)] bg-[var(--bg-elevated)]">
            {footer}
          </div>
        )}
      </div>
    </div>
  );
};

/* ---------- Confirm Dialog ---------- */
export const ConfirmDialog: React.FC<{
  open: boolean;
  onClose: () => void;
  onConfirm: () => void | Promise<void>;
  title: string;
  description: React.ReactNode;
  confirmLabel?: string;
  tone?: 'danger' | 'accent' | 'primary';
  loading?: boolean;
}> = ({ open, onClose, onConfirm, title, description, confirmLabel = '确认执行', tone = 'danger', loading }) => (
  <Modal
    open={open}
    onClose={onClose}
    title={title}
    widthClass="max-w-[440px]"
    footer={
      <>
        <Button variant="ghost" onClick={onClose} disabled={loading}>
          取消
        </Button>
        <Button variant={tone} onClick={onConfirm} loading={loading}>
          {confirmLabel}
        </Button>
      </>
    }
  >
    <div className="text-[13px] text-[var(--ink-muted)] leading-relaxed">{description}</div>
  </Modal>
);

/* ---------- Empty State ---------- */
export const EmptyState: React.FC<{ text?: string; sub?: string }> = ({ text = '暂无数据', sub }) => (
  <div className="py-10 px-4 flex flex-col items-center justify-center text-center text-[var(--ink-faint)]">
    <Inbox className="w-7 h-7 mb-2 opacity-50" />
    <div className="text-[13px] font-medium text-[var(--ink-muted)]">{text}</div>
    {sub && <div className="text-xs mt-1">{sub}</div>}
  </div>
);

/* ---------- Switch Toggle ---------- */
export const Switch: React.FC<{
  checked: boolean;
  onChange: (next: boolean) => void;
  disabled?: boolean;
  label?: React.ReactNode;
  title?: string;
}> = ({ checked, onChange, disabled, label, title }) => (
  <label
    title={title}
    className={cn(
      'inline-flex items-center gap-2 select-none text-[13px]',
      disabled ? 'opacity-50 cursor-not-allowed' : 'cursor-pointer',
    )}
  >
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      disabled={disabled}
      onClick={() => !disabled && onChange(!checked)}
      className={cn(
        'relative inline-flex h-[18px] w-[32px] shrink-0 items-center rounded-full border transition-colors',
        checked
          ? 'bg-[var(--accent)] border-[var(--accent)]'
          : 'bg-[var(--bg)] border-[var(--border-strong)]',
      )}
    >
      <span
        className={cn(
          'inline-block h-[12px] w-[12px] rounded-full transition-transform',
          checked ? 'translate-x-[16px] bg-[var(--accent-ink)]' : 'translate-x-[2px] bg-[var(--ink-muted)]',
        )}
      />
    </button>
    {label && <span className="text-[var(--ink)]">{label}</span>}
  </label>
);

/* ---------- Segmented Tabs ---------- */
export function Segmented<T extends string>({
  value,
  onChange,
  options,
  size = 'sm',
}: {
  value: T;
  onChange: (v: T) => void;
  options: Array<{ value: T; label: React.ReactNode }>;
  size?: 'xs' | 'sm';
}) {
  return (
    <div className="inline-flex items-center p-0.5 rounded-[8px] bg-[var(--bg)] border border-[var(--border)]">
      {options.map((o) => {
        const active = o.value === value;
        return (
          <button
            key={o.value}
            type="button"
            onClick={() => onChange(o.value)}
            className={cn(
              'font-semibold rounded-[6px] transition-colors cursor-pointer whitespace-nowrap',
              size === 'xs' ? 'px-2 py-1 text-[11px]' : 'px-3 py-1 text-xs',
              active
                ? 'bg-[var(--accent-bg)] text-[var(--accent)] border border-[var(--accent)]/35'
                : 'text-[var(--ink-muted)] hover:text-[var(--ink)] border border-transparent',
            )}
          >
            {o.label}
          </button>
        );
      })}
    </div>
  );
}
