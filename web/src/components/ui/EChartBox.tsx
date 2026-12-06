import React, { useEffect, useRef } from 'react';
import * as echarts from 'echarts';
import { useUiStore } from '@/stores/useUiStore';
import { cn } from '@/lib/format';

export const EChartBox: React.FC<{
  option: echarts.EChartsOption;
  height?: number | string;
  className?: string;
  onClick?: (params: unknown) => void;
}> = ({ option, height = 300, className, onClick }) => {
  const hostRef = useRef<HTMLDivElement | null>(null);
  const instRef = useRef<echarts.ECharts | null>(null);
  const theme = useUiStore((s) => s.theme);

  useEffect(() => {
    const el = hostRef.current;
    if (!el) return;
    const chart = echarts.init(el, undefined, { renderer: 'canvas' });
    instRef.current = chart;

    const ro = new ResizeObserver(() => {
      chart.resize();
    });
    ro.observe(el);

    return () => {
      ro.disconnect();
      chart.dispose();
      instRef.current = null;
    };
  }, []);

  useEffect(() => {
    const chart = instRef.current;
    if (!chart) return;
    chart.setOption(option, { notMerge: true, lazyUpdate: true });
  }, [option, theme]);

  useEffect(() => {
    const chart = instRef.current;
    if (!chart || !onClick) return;
    chart.on('click', onClick);
    return () => {
      chart.off('click', onClick);
    };
  }, [onClick]);

  return <div ref={hostRef} style={{ height }} className={cn('w-full', className)} />;
};

export function chartColors(theme: 'dark' | 'light') {
  return theme === 'dark'
    ? {
        text: '#8fa1b7',
        muted: '#64748b',
        grid: 'rgba(148,163,184,0.10)',
        axis: 'rgba(148,163,184,0.22)',
        tooltipBg: '#161e2a',
        tooltipBorder: '#2e3c50',
        tooltipText: '#f1f5f9',
        up: '#f05252',
        down: '#22c58b',
        info: '#38bdf8',
        accent: '#e2bd62',
        warn: '#f59e0b',
      }
    : {
        text: '#475569',
        muted: '#64748b',
        grid: 'rgba(15,23,42,0.08)',
        axis: 'rgba(15,23,42,0.20)',
        tooltipBg: '#ffffff',
        tooltipBorder: '#cbd5e1',
        tooltipText: '#0f172a',
        up: '#dc2626',
        down: '#059669',
        info: '#0284c7',
        accent: '#b4831f',
        warn: '#d97706',
      };
}
