import { useSyncExternalStore } from 'react';
import { apiFetchLong } from '../api/client';

export interface ContextBuild {
  DatabaseId: string;
  DatabaseName: string;
  ProviderId: string;
  ProviderName: string;
  Prompt: string;
  Status: 'running' | 'success' | 'error';
  StartedAt: number;
  TotalMs: number;
  Context: string;
  Error: string;
}

export interface ContextBuildsState {
  Builds: ContextBuild[];
  /** Database whose build is on screen in the Build Context dialog, so it needs no notice. */
  WatchedDatabaseId: string | null;
}

type BuiltListener = (build: ContextBuild) => void;

// Builds live outside the pages, so that closing the dialog or moving to another page does not lose track of them.
let state: ContextBuildsState = { Builds: [], WatchedDatabaseId: null };
const listeners = new Set<() => void>();
const builtListeners = new Set<BuiltListener>();

function publish(next: Partial<ContextBuildsState>) {
  state = { ...state, ...next };
  listeners.forEach(listener => listener());
}

function replaceBuild(build: ContextBuild) {
  publish({ Builds: [...state.Builds.filter(existing => existing.DatabaseId !== build.DatabaseId), build] });
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

export function useContextBuilds() {
  return useSyncExternalStore(subscribe, () => state);
}

export function useContextBuild(databaseId: string | null | undefined) {
  return useContextBuilds().Builds.find(build => build.DatabaseId === databaseId) || null;
}

/** Calls the listener after a build was saved. Returns the function that stops listening. */
export function onContextBuilt(listener: BuiltListener) {
  builtListeners.add(listener);
  return () => { builtListeners.delete(listener); };
}

export function watchContextBuild(databaseId: string) {
  publish({ WatchedDatabaseId: databaseId });
  return () => { if (state.WatchedDatabaseId === databaseId) publish({ WatchedDatabaseId: null }); };
}

/** Forgets a finished build. A running one stays. */
export function dismissContextBuild(databaseId: string) {
  publish({ Builds: state.Builds.filter(build => build.DatabaseId !== databaseId || build.Status === 'running') });
}

export async function startContextBuild(request: Pick<ContextBuild, 'DatabaseId' | 'DatabaseName' | 'ProviderId' | 'ProviderName' | 'Prompt'>) {
  if (state.Builds.some(build => build.DatabaseId === request.DatabaseId && build.Status === 'running')) return;

  const running: ContextBuild = { ...request, Status: 'running', StartedAt: Date.now(), TotalMs: 0, Context: '', Error: '' };
  replaceBuild(running);

  const outcome = await requestBuild(running);
  const finished: ContextBuild = { ...running, ...outcome, TotalMs: Date.now() - running.StartedAt };
  replaceBuild(finished);
  if (finished.Status === 'success') builtListeners.forEach(listener => listener(finished));
}

async function requestBuild(build: ContextBuild): Promise<Pick<ContextBuild, 'Status' | 'Context' | 'Error'>> {
  try {
    const response = await apiFetchLong(`/v1/database/${build.DatabaseId}/context/build`, {
      method: 'POST',
      body: JSON.stringify({ ProviderId: build.ProviderId || null, Prompt: build.Prompt }),
    });

    if (response.status === 401) return failed('Your session has ended. Sign in and try again.');

    const data = await response.json();
    if (!response.ok || !data.Success) {
      const parts = [data.Error, data.Description, data.Message].filter(Boolean);
      return failed(parts.length > 0 ? parts.join(': ') : 'Context build failed.');
    }

    return { Status: 'success', Context: data.Context || '', Error: '' };
  } catch {
    return failed('The connection was lost. The build may still finish on the server, so check the saved context before you run it again.');
  }
}

function failed(error: string): Pick<ContextBuild, 'Status' | 'Context' | 'Error'> {
  return { Status: 'error', Context: '', Error: error };
}
