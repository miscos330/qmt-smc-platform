import { registerOverlay } from 'klinecharts';

let registered = false;

export interface ZoneExtendData {
  kind: 'ob' | 'fvg';
  bull: boolean;
  active: boolean;
  breaker?: boolean;
  label: string;
}

export interface StructExtendData {
  label: string;
  bull: boolean;
  scale: string;
}

export interface PinExtendData {
  text: string;
  color: string;
  bg: string;
  direction: 'up' | 'down' | 'dot';
  blocked?: boolean;
}

export interface PlanExtendData {
  label: string;
  side: 'buy' | 'sell';
}

export function ensureSmcOverlaysRegistered(): void {
  if (registered) return;
  registered = true;

  // 1. Order Block (OB) & Fair Value Gap (FVG) rectangle zone
  registerOverlay({
    name: 'smcZoneBox',
    totalStep: 3,
    needDefaultPointFigure: false,
    needDefaultXAxisFigure: false,
    needDefaultYAxisFigure: false,
    createPointFigures: ({ coordinates, overlay }) => {
      if (coordinates.length < 2) return [];
      const [p1, p2] = coordinates;
      const ext = (overlay.extendData || {}) as ZoneExtendData;
      const x = Math.min(p1.x, p2.x);
      const y = Math.min(p1.y, p2.y);
      const width = Math.max(8, Math.abs(p2.x - p1.x));
      const height = Math.max(4, Math.abs(p2.y - p1.y));

      const alphaFill = ext.active ? 0.14 : 0.055;
      const alphaBorder = ext.active ? 0.62 : 0.28;

      let fill = `rgba(240, 82, 82, ${alphaFill})`;
      let border = `rgba(240, 82, 82, ${alphaBorder})`;
      let textCol = ext.active ? '#f87171' : 'rgba(248,113,113,0.55)';

      if (ext.kind === 'ob') {
        if (!ext.bull) {
          fill = `rgba(34, 197, 139, ${alphaFill})`;
          border = `rgba(34, 197, 139, ${alphaBorder})`;
          textCol = ext.active ? '#34d399' : 'rgba(52,211,153,0.55)';
        }
      } else {
        // FVG: gold for bullish demand gap, sky-blue for bearish supply gap
        if (ext.bull) {
          fill = `rgba(234, 179, 8, ${alphaFill})`;
          border = `rgba(234, 179, 8, ${alphaBorder})`;
          textCol = ext.active ? '#facc15' : 'rgba(250,204,21,0.55)';
        } else {
          fill = `rgba(56, 189, 248, ${alphaFill})`;
          border = `rgba(56, 189, 248, ${alphaBorder})`;
          textCol = ext.active ? '#38bdf8' : 'rgba(56,189,248,0.55)';
        }
      }

      return [
        {
          type: 'rect',
          ignoreEvent: true,
          attrs: { x, y, width, height },
          styles: {
            style: 'stroke_fill',
            color: fill,
            borderColor: border,
            borderSize: 1,
            borderStyle: ext.kind === 'fvg' || !ext.active ? 'dashed' : 'solid',
            borderDashedValue: [4, 3],
          },
        },
        {
          type: 'text',
          ignoreEvent: true,
          attrs: {
            x: x + width - 4,
            y: y + Math.min(12, height / 2 + 4),
            text: ext.label || '',
            align: 'right',
            baseline: 'middle',
          },
          styles: {
            color: textCol,
            size: 10,
            weight: 600,
            family: 'JetBrains Mono, ui-monospace, monospace',
            backgroundColor: 'transparent',
            borderSize: 0,
            paddingLeft: 2,
            paddingRight: 2,
          },
        },
      ];
    },
  });

  // 2. BOS / CHoCH / MSS horizontal structure break line
  registerOverlay({
    name: 'smcStructLine',
    totalStep: 3,
    needDefaultPointFigure: false,
    needDefaultXAxisFigure: false,
    needDefaultYAxisFigure: false,
    createPointFigures: ({ coordinates, overlay }) => {
      if (coordinates.length < 2) return [];
      const [p1, p2] = coordinates;
      const ext = (overlay.extendData || {}) as StructExtendData;
      const col = ext.bull ? '#f05252' : '#22c58b';
      const isSwing = ext.scale === 'swing';
      const midX = (p1.x + p2.x) / 2;
      return [
        {
          type: 'line',
          ignoreEvent: true,
          attrs: { coordinates: [p1, { x: p2.x, y: p1.y }] },
          styles: {
            style: isSwing ? 'solid' : 'dashed',
            color: col,
            size: isSwing ? 1.5 : 1,
            dashedValue: [4, 3],
          },
        },
        {
          type: 'text',
          ignoreEvent: true,
          attrs: {
            x: midX,
            y: ext.bull ? p1.y - 4 : p1.y + 11,
            text: ext.label || 'BOS',
            align: 'center',
            baseline: 'middle',
          },
          styles: {
            color: col,
            size: isSwing ? 10 : 9,
            weight: 700,
            family: 'JetBrains Mono, ui-monospace, monospace',
            backgroundColor: 'transparent',
            borderSize: 0,
          },
        },
      ];
    },
  });

  // 3. Pending FVG / Price-trigger horizontal ray
  registerOverlay({
    name: 'smcPlanLine',
    totalStep: 2,
    needDefaultPointFigure: false,
    needDefaultXAxisFigure: false,
    needDefaultYAxisFigure: true,
    createPointFigures: ({ coordinates, bounding, overlay }) => {
      if (coordinates.length < 1) return [];
      const y = coordinates[0].y;
      const ext = (overlay.extendData || {}) as PlanExtendData;
      const col = '#a78bfa';
      return [
        {
          type: 'line',
          ignoreEvent: true,
          attrs: {
            coordinates: [
              { x: 0, y },
              { x: bounding.width, y },
            ],
          },
          styles: { style: 'dashed', color: col, size: 1.2, dashedValue: [6, 4] },
        },
        {
          type: 'text',
          ignoreEvent: true,
          attrs: { x: 8, y: y - 8, text: ext.label || '计划', align: 'left', baseline: 'bottom' },
          styles: {
            color: '#e9d5ff',
            backgroundColor: 'rgba(109, 40, 217, 0.72)',
            borderColor: col,
            borderSize: 1,
            borderRadius: 4,
            paddingLeft: 5,
            paddingRight: 5,
            paddingTop: 2,
            paddingBottom: 2,
            size: 10,
            weight: 600,
          },
        },
      ];
    },
  });

  // 4. Signal / Order / Backtest pin marker
  registerOverlay({
    name: 'smcTradePin',
    totalStep: 2,
    needDefaultPointFigure: false,
    needDefaultXAxisFigure: false,
    needDefaultYAxisFigure: false,
    createPointFigures: ({ coordinates, overlay }) => {
      if (coordinates.length < 1) return [];
      const { x, y } = coordinates[0];
      const ext = (overlay.extendData || {}) as PinExtendData;
      const offsetY = ext.direction === 'up' ? 16 : ext.direction === 'down' ? -16 : 0;
      const triSize = ext.blocked ? 4 : 5.5;

      const figs: Array<Record<string, unknown>> = [];
      if (ext.direction === 'up') {
        figs.push({
          type: 'polygon',
          ignoreEvent: true,
          attrs: {
            coordinates: [
              { x, y: y + 4 },
              { x: x - triSize, y: y + 4 + triSize * 1.4 },
              { x: x + triSize, y: y + 4 + triSize * 1.4 },
            ],
          },
          styles: { style: 'fill', color: ext.color },
        });
      } else if (ext.direction === 'down') {
        figs.push({
          type: 'polygon',
          ignoreEvent: true,
          attrs: {
            coordinates: [
              { x, y: y - 4 },
              { x: x - triSize, y: y - 4 - triSize * 1.4 },
              { x: x + triSize, y: y - 4 - triSize * 1.4 },
            ],
          },
          styles: { style: 'fill', color: ext.color },
        });
      } else {
        figs.push({
          type: 'circle',
          ignoreEvent: true,
          attrs: { x, y, r: 3.5 },
          styles: { style: 'fill', color: ext.color },
        });
      }

      if (ext.text) {
        figs.push({
          type: 'text',
          ignoreEvent: true,
          attrs: {
            x,
            y: y + offsetY + (ext.direction === 'up' ? 9 : -9),
            text: ext.text,
            align: 'center',
            baseline: 'middle',
          },
          styles: {
            color: ext.blocked ? '#cbd5e1' : '#ffffff',
            backgroundColor: ext.bg,
            borderColor: ext.color,
            borderSize: ext.blocked ? 1 : 0,
            borderRadius: 3,
            paddingLeft: 4,
            paddingRight: 4,
            paddingTop: 1,
            paddingBottom: 1,
            size: 9.5,
            weight: 700,
          },
        });
      }
      return figs as never;
    },
  });

  // 5. ATR trailing stop polyline
  registerOverlay({
    name: 'smcAtrLine',
    totalStep: 2,
    needDefaultPointFigure: false,
    needDefaultXAxisFigure: false,
    needDefaultYAxisFigure: false,
    createPointFigures: ({ coordinates }) => {
      if (coordinates.length < 2) return [];
      return [
        {
          type: 'line',
          ignoreEvent: true,
          attrs: { coordinates },
          styles: { style: 'dashed', color: '#f59e0b', size: 1.25, dashedValue: [3, 3] },
        },
      ];
    },
  });
}
