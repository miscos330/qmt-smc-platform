import { create } from 'zustand';
import type { LiveEventItem } from '@/lib/types';

export type ThemeMode = 'dark' | 'light';
export type DensityMode = 'comfortable' | 'compact';
export type ChartPeriod = 'timeline' | '1m' | '15m' | '60m' | '1d';
export type RiskActionKind = 'kill' | 'cancel' | 'resume';

export interface ActiveChartTarget {
  symbol: string;
  name?: string;
  period?: ChartPeriod;
  clientId?: string;
  backtestRunId?: string;
}

const UI_PREF_SLOT = 'ui-prefs';

interface SavedPrefs {
  theme?: ThemeMode;
  density?: DensityMode;
  sidebarCollapsed?: boolean;
  unitCompact?: boolean;
}

function loadPrefs(): SavedPrefs {
  try {
    if (typeof window === 'undefined' || !window.localStorage) return {};
    const raw = window.localStorage.getItem(UI_PREF_SLOT);
    if (!raw) return {};
    const p = JSON.parse(raw) as SavedPrefs;
    return p && typeof p === 'object' ? p : {};
  } catch {
    return {};
  }
}

function savePrefs(p: SavedPrefs): void {
  try {
    if (typeof window === 'undefined' || !window.localStorage) return;
    window.localStorage.setItem(UI_PREF_SLOT, JSON.stringify(p));
  } catch {
    // ignore storage quota
  }
}

function applyDomPrefs(theme: ThemeMode, density: DensityMode): void {
  if (typeof document === 'undefined') return;
  document.documentElement.setAttribute('data-theme', theme);
  document.documentElement.setAttribute('data-density', density);
}

const init = loadPrefs();
const initTheme: ThemeMode = init.theme === 'light' ? 'light' : 'dark';
const initDensity: DensityMode = init.density === 'compact' ? 'compact' : 'comfortable';
applyDomPrefs(initTheme, initDensity);

interface UiState {
  theme: ThemeMode;
  density: DensityMode;
  sidebarCollapsed: boolean;
  mobileNavOpen: boolean;
  unitCompact: boolean;
  cmdOpen: boolean;
  activeChart: ActiveChartTarget | null;
  riskModal: { open: boolean; kind: RiskActionKind; clientId: string };
  signalrState: 'connecting' | 'connected' | 'reconnecting' | 'offline';
  liveEvents: LiveEventItem[];

  toggleTheme: () => void;
  toggleDensity: () => void;
  toggleSidebar: () => void;
  setMobileNavOpen: (open: boolean) => void;
  toggleUnitCompact: () => void;
  setCmdOpen: (open: boolean) => void;
  openChart: (target: ActiveChartTarget) => void;
  closeChart: () => void;
  openRiskModal: (kind: RiskActionKind, clientId?: string) => void;
  closeRiskModal: () => void;
  setSignalrState: (s: UiState['signalrState']) => void;
  pushLiveEvent: (ev: Omit<LiveEventItem, 'id'>) => void;
}

export const useUiStore = create<UiState>((set, get) => ({
  theme: initTheme,
  density: initDensity,
  sidebarCollapsed: Boolean(init.sidebarCollapsed),
  mobileNavOpen: false,
  unitCompact: Boolean(init.unitCompact),
  cmdOpen: false,
  activeChart: null,
  riskModal: { open: false, kind: 'kill', clientId: '' },
  signalrState: 'offline',
  liveEvents: [],

  toggleTheme: () => {
    const next: ThemeMode = get().theme === 'dark' ? 'light' : 'dark';
    applyDomPrefs(next, get().density);
    savePrefs({
      theme: next,
      density: get().density,
      sidebarCollapsed: get().sidebarCollapsed,
      unitCompact: get().unitCompact,
    });
    set({ theme: next });
  },

  toggleDensity: () => {
    const next: DensityMode = get().density === 'comfortable' ? 'compact' : 'comfortable';
    applyDomPrefs(get().theme, next);
    savePrefs({
      theme: get().theme,
      density: next,
      sidebarCollapsed: get().sidebarCollapsed,
      unitCompact: get().unitCompact,
    });
    set({ density: next });
  },

  toggleSidebar: () => {
    const next = !get().sidebarCollapsed;
    savePrefs({
      theme: get().theme,
      density: get().density,
      sidebarCollapsed: next,
      unitCompact: get().unitCompact,
    });
    set({ sidebarCollapsed: next });
  },

  setMobileNavOpen: (mobileNavOpen) => set({ mobileNavOpen }),

  toggleUnitCompact: () => {
    const next = !get().unitCompact;
    savePrefs({
      theme: get().theme,
      density: get().density,
      sidebarCollapsed: get().sidebarCollapsed,
      unitCompact: next,
    });
    set({ unitCompact: next });
  },

  setCmdOpen: (cmdOpen) => set({ cmdOpen }),
  openChart: (activeChart) => set({ activeChart }),
  closeChart: () => set({ activeChart: null }),
  openRiskModal: (kind, clientId = '') => set({ riskModal: { open: true, kind, clientId } }),
  closeRiskModal: () => set((s) => ({ riskModal: { ...s.riskModal, open: false } })),
  setSignalrState: (signalrState) => set({ signalrState }),
  pushLiveEvent: (ev) =>
    set((s) => ({
      liveEvents: [{ ...ev, id: `${ev.ts}-${Math.random().toString(36).slice(2, 7)}` }, ...s.liveEvents].slice(0, 60),
    })),
}));
