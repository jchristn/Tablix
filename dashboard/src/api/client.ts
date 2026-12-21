import type { RuntimeConfig } from '../types';

let cachedConfig: RuntimeConfig | null = null;

export async function getServerUrl(): Promise<string> {
  const override = getServerUrlOverride();
  if (override) return override;

  const config = await getRuntimeConfig();
  return config.serverUrl ?? '';
}

export async function getDisplayServerUrl(): Promise<string> {
  const override = getServerUrlOverride();
  if (override) return override;

  const config = await getRuntimeConfig();
  return config.displayServerUrl || config.serverUrl || 'http://localhost:9100';
}

export function setServerUrlOverride(serverUrl: string) {
  const trimmed = serverUrl.trim();
  if (trimmed.length > 0) {
    localStorage.setItem('tablix_server_url', trimmed);
  } else {
    localStorage.removeItem('tablix_server_url');
  }
}

function getServerUrlOverride() {
  return localStorage.getItem('tablix_server_url') || '';
}

async function getRuntimeConfig(): Promise<RuntimeConfig> {
  if (cachedConfig) return cachedConfig;

  // Try fetched runtime config first (for Docker deployments)
  try {
    const response = await fetch('/config.json');
    if (response.ok) {
      cachedConfig = await response.json();
      if (cachedConfig) return cachedConfig;
    }
  } catch {
    // fall through
  }

  // Fall back to Vite env var (for development)
  const envUrl = import.meta.env.VITE_TABLIX_SERVER_URL || import.meta.env.TABLIX_SERVER_URL;
  if (envUrl) {
    cachedConfig = { serverUrl: envUrl, displayServerUrl: envUrl };
    return cachedConfig;
  }

  // Default
  cachedConfig = { serverUrl: 'http://localhost:9100', displayServerUrl: 'http://localhost:9100' };
  return cachedConfig;
}

export async function apiFetch(path: string, options: RequestInit = {}): Promise<Response> {
  const baseUrl = await getServerUrl();
  const apiKey = sessionStorage.getItem('tablix_api_key') || '';

  const headers = new Headers(options.headers);

  if (options.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  if (apiKey) {
    headers.set('Authorization', `Bearer ${apiKey}`);
  }

  return fetch(`${baseUrl}${path}`, {
    ...options,
    headers,
  });
}

/**
 * For requests that can take minutes, such as model calls. Tablix keeps the connection alive with an event stream when
 * the answer is slow, so a load balancer does not close it. The caller gets the same response either way.
 */
export async function apiFetchLong(path: string, options: RequestInit = {}): Promise<Response> {
  const headers = new Headers(options.headers);
  headers.set('Accept', 'application/json, text/event-stream');

  const response = await apiFetch(path, { ...options, headers });
  if (!(response.headers.get('Content-Type') || '').includes('text/event-stream')) return response;

  const text = await response.text();
  const frame = text.split('\n\n').find(item => item.startsWith('event: result\n'));
  if (!frame) throw new Error('The connection closed before the request finished.');

  const result: { StatusCode: number; Body: unknown } = JSON.parse(frame.slice(frame.indexOf('data: ') + 6));
  return Response.json(result.Body, { status: result.StatusCode });
}
