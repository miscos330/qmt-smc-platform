import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr';
import type { QueryClient } from '@tanstack/react-query';
import { getCsrfToken, refreshCsrfToken } from './http';
import { useUiStore } from '@/stores/useUiStore';

interface ServerTerminalEvent {
  topic: string;
  clientId?: string | null;
  ts: number;
  summary?: string | null;
}

const TOPIC_INVALIDATIONS: Record<string, string[][]> = {
  heartbeat: [['summary'], ['clients'], ['compliance']],
  positions: [['positions'], ['summary'], ['clients'], ['operator-positions'], ['advisor']],
  account: [['summary'], ['clients'], ['positions'], ['equity'], ['advisor']],
  orders: [['orders-today'], ['orders'], ['compliance'], ['operator-records'], ['operator-perf'], ['positions']],
  signals: [['signals'], ['market-overview']],
  plans: [['plans']],
  compliance: [['compliance'], ['clients'], ['summary']],
  backtest: [['backtest-runs'], ['backtest-result']],
  connection: [['clients'], ['summary'], ['connlogs']],
  logs: [['clientlogs']],
  command_ack: [['clients'], ['plans'], ['positions']],
};

export function startTerminalRealtime(queryClient: QueryClient): () => void {
  const store = useUiStore.getState();
  let stopped = false;
  let conn: HubConnection | null = null;
  const timers = new Map<string, ReturnType<typeof setTimeout>>();

  const scheduleInvalidate = (topic: string) => {
    const keys = TOPIC_INVALIDATIONS[topic];
    if (!keys) return;
    if (timers.has(topic)) return;
    const t = setTimeout(() => {
      timers.delete(topic);
      for (const k of keys) {
        void queryClient.invalidateQueries({ queryKey: k });
      }
    }, 350);
    timers.set(topic, t);
  };

  const connect = async () => {
    if (stopped) return;
    store.setSignalrState('connecting');
    if (!getCsrfToken()) {
      await refreshCsrfToken();
    }
    if (stopped) return;

    const builder = new HubConnectionBuilder()
      .withUrl('./hubs/terminal', {
        withCredentials: true,
        headers: getCsrfToken() ? { 'X-CSRF-Token': getCsrfToken() } : undefined,
      })
      .withAutomaticReconnect([1000, 3000, 8000, 15000, 30000])
      .configureLogging(LogLevel.Warning);

    conn = builder.build();

    conn.on('terminal_event', (raw: ServerTerminalEvent) => {
      if (!raw || !raw.topic) return;
      const topic = String(raw.topic);
      scheduleInvalidate(topic);
      if (raw.summary) {
        useUiStore.getState().pushLiveEvent({
          topic,
          clientId: raw.clientId,
          ts: raw.ts || Date.now(),
          summary: raw.summary,
        });
      }
    });

    conn.onreconnecting(() => {
      if (!stopped) useUiStore.getState().setSignalrState('reconnecting');
    });
    conn.onreconnected(() => {
      if (!stopped) {
        useUiStore.getState().setSignalrState('connected');
        void queryClient.invalidateQueries({ queryKey: ['summary'] });
        void queryClient.invalidateQueries({ queryKey: ['clients'] });
        void queryClient.invalidateQueries({ queryKey: ['compliance'] });
      }
    });
    conn.onclose(() => {
      if (!stopped) useUiStore.getState().setSignalrState('offline');
    });

    try {
      await conn.start();
      if (!stopped) useUiStore.getState().setSignalrState('connected');
    } catch {
      if (!stopped) useUiStore.getState().setSignalrState('offline');
    }
  };

  void connect();

  return () => {
    stopped = true;
    for (const t of timers.values()) clearTimeout(t);
    timers.clear();
    if (conn && conn.state !== HubConnectionState.Disconnected) {
      void conn.stop().catch(() => undefined);
    }
    useUiStore.getState().setSignalrState('offline');
  };
}
