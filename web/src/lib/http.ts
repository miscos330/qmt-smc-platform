/**
 * Strictly in-memory CSRF token + typed HTTP client.
 * Security contract: NEVER store auth credentials or CSRF tokens in browser storage.
 */

let _csrfToken = '';

export function setCsrfToken(token: string | null | undefined): void {
  if (typeof token === 'string' && token.length > 0) {
    _csrfToken = token;
  }
}

export function clearCsrfToken(): void {
  _csrfToken = '';
}

export function getCsrfToken(): string {
  return _csrfToken;
}

export class ApiError extends Error {
  status: number;
  payload: unknown;
  constructor(status: number, message: string, payload?: unknown) {
    super(message);
    this.status = status;
    this.payload = payload;
  }
}

function isMutating(method: string): boolean {
  const m = method.toUpperCase();
  return m !== 'GET' && m !== 'HEAD' && m !== 'OPTIONS';
}

export async function refreshCsrfToken(): Promise<string> {
  try {
    const r = await fetch('./api/auth/me', {
      method: 'GET',
      credentials: 'same-origin',
      headers: { Accept: 'application/json' },
    });
    if (r.ok) {
      const d = await r.json().catch(() => null);
      if (d && typeof d.csrf_token === 'string') {
        setCsrfToken(d.csrf_token);
        return _csrfToken;
      }
    }
  } catch {
    // ignore transient failure
  }
  return '';
}

async function rawFetch(path: string, init: RequestInit = {}, retried = false): Promise<Response> {
  const url = path.startsWith('./') || path.startsWith('/') ? path : `./${path}`;
  const method = (init.method || 'GET').toUpperCase();
  const headers = new Headers(init.headers || {});

  if (isMutating(method) && !url.includes('api/auth/login')) {
    if (!_csrfToken) {
      await refreshCsrfToken();
    }
    if (_csrfToken) {
      headers.set('X-CSRF-Token', _csrfToken);
    }
  }

  const resp = await fetch(url, {
    ...init,
    method,
    headers,
    credentials: 'same-origin',
  });

  if (
    !retried &&
    resp.status === 403 &&
    isMutating(method) &&
    !url.includes('api/auth/login')
  ) {
    const body = await resp.clone().json().catch(() => null);
    if (body && body.msg === 'csrf_token_invalid') {
      const fresh = await refreshCsrfToken();
      if (fresh) {
        return rawFetch(path, init, true);
      }
    }
  }

  if (resp.ok && (url.includes('api/auth/login') || url.includes('api/auth/me'))) {
    const body = await resp.clone().json().catch(() => null);
    if (body && typeof body.csrf_token === 'string') {
      setCsrfToken(body.csrf_token);
    }
  }

  if (url.includes('api/auth/logout') && resp.ok) {
    clearCsrfToken();
  }

  return resp;
}

export async function getJson<T = unknown>(path: string, signal?: AbortSignal): Promise<T> {
  const r = await rawFetch(path, { method: 'GET', signal });
  const text = await r.text();
  let data: unknown = null;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch {
      if (!r.ok) throw new ApiError(r.status, `HTTP ${r.status}`, text);
      throw new ApiError(r.status, '服务端返回了非 JSON 响应', text);
    }
  }
  if (!r.ok) {
    const msg =
      (data && typeof data === 'object' && 'msg' in data && typeof (data as { msg?: unknown }).msg === 'string'
        ? (data as { msg: string }).msg
        : null) || `HTTP ${r.status}`;
    throw new ApiError(r.status, msg, data);
  }
  return data as T;
}

export async function postJson<T = unknown>(path: string, body?: unknown): Promise<T> {
  const hasBody = body !== undefined;
  const r = await rawFetch(path, {
    method: 'POST',
    headers: hasBody ? { 'Content-Type': 'application/json' } : undefined,
    body: hasBody ? JSON.stringify(body) : undefined,
  });
  const text = await r.text();
  let data: unknown = null;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch {
      throw new ApiError(r.status, `非 JSON 响应 (HTTP ${r.status})`, text);
    }
  }
  if (!r.ok) {
    const msg =
      (data && typeof data === 'object' && 'msg' in data && typeof (data as { msg?: unknown }).msg === 'string'
        ? (data as { msg: string }).msg
        : null) || `HTTP ${r.status}`;
    throw new ApiError(r.status, msg, data);
  }
  return data as T;
}

export async function postForm<T = unknown>(path: string, formData: FormData): Promise<T> {
  const r = await rawFetch(path, { method: 'POST', body: formData });
  const data = await r.json().catch(() => null);
  if (!r.ok) {
    const msg =
      (data && typeof data === 'object' && 'msg' in data && typeof data.msg === 'string' ? data.msg : null) ||
      `HTTP ${r.status}`;
    throw new ApiError(r.status, msg, data);
  }
  return data as T;
}

export function triggerDownload(path: string): void {
  const url = path.startsWith('./') || path.startsWith('/') ? path : `./${path}`;
  const a = document.createElement('a');
  a.href = url;
  a.rel = 'noopener';
  document.body.appendChild(a);
  a.click();
  setTimeout(() => a.remove(), 0);
}
