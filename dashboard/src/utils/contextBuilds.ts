import { apiFetch } from '../api/client';
import type { ContextBuildProgressEvent } from '../types';
import { readEventStream } from './eventStream';
import { createStore, useStore } from './store';

export type ContextBuildStage = 'prepared' | 'reading' | 'thinking' | 'writing' | 'saving';

export interface ContextBuild {
  DatabaseId: string;
  DatabaseName: string;
  ProviderId: string;
  ProviderName: string;
  Prompt: string;
  Status: 'running' | 'success' | 'error';
  Stage: ContextBuildStage;
  /** When each stage was reached. A stage the model skipped is missing. */
  StageStartedAt: Partial<Record<ContextBuildStage, number>>;
  TablesIncluded: number | null;
  TableCount: number | null;
  PromptTokens: number | null;
  OutputCharacters: number;
  StartedAt: number;
  TotalMs: number;
  /** The text written so far, and the saved context after success. */
  Context: string;
  Error: string;
}

type BuiltListener = (build: ContextBuild) => void;

const store = createStore({
  Builds: [] as ContextBuild[],
  /** Database whose build is on screen, so it needs no notice. */
  WatchedDatabaseId: null as string | null,
});
const builtListeners = new Set<BuiltListener>();

function replaceBuild(build: ContextBuild) {
  store.set({ Builds: [...store.get().Builds.filter(existing => existing.DatabaseId !== build.DatabaseId), build] });
}

export function useContextBuilds() {
  return useStore(store);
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
  store.set({ WatchedDatabaseId: databaseId });
  return () => { if (store.get().WatchedDatabaseId === databaseId) store.set({ WatchedDatabaseId: null }); };
}

/** Forgets a finished build. A running one stays. */
export function dismissContextBuild(databaseId: string) {
  store.set({ Builds: store.get().Builds.filter(build => build.DatabaseId !== databaseId || build.Status === 'running') });
}

/** Resolves with the finished build, or with null when one is already running for this database. */
export async function startContextBuild(request: Pick<ContextBuild, 'DatabaseId' | 'DatabaseName' | 'ProviderId' | 'ProviderName' | 'Prompt'>) {
  if (store.get().Builds.some(build => build.DatabaseId === request.DatabaseId && build.Status === 'running')) return null;

  const startedAt = Date.now();
  let build: ContextBuild = {
    ...request,
    Status: 'running',
    Stage: 'prepared',
    StageStartedAt: { prepared: startedAt },
    TablesIncluded: null,
    TableCount: null,
    PromptTokens: null,
    OutputCharacters: 0,
    StartedAt: startedAt,
    TotalMs: 0,
    Context: '',
    Error: '',
  };

  function update(patch: Partial<ContextBuild>) {
    build = { ...build, ...patch };
    replaceBuild(build);
  }

  function finish(patch: Pick<ContextBuild, 'Status'> & Partial<ContextBuild>) {
    update({ ...patch, TotalMs: Date.now() - startedAt });
  }

  function handleEvent(event: ContextBuildProgressEvent) {
    if (event.EventType === 'completed') {
      finish({ Status: 'success', Context: event.Result?.Context || '' });
    } else if (event.EventType === 'failed') {
      finish({ Status: 'error', Error: event.Error || 'Context build failed.' });
    } else {
      const stage = event.Stage as ContextBuildStage;
      update({
        Stage: stage,
        StageStartedAt: build.StageStartedAt[stage] ? build.StageStartedAt : { ...build.StageStartedAt, [stage]: Date.now() },
        TablesIncluded: event.TablesIncluded ?? build.TablesIncluded,
        TableCount: event.TableCount ?? build.TableCount,
        PromptTokens: event.PromptTokens ?? build.PromptTokens,
        OutputCharacters: event.OutputCharacters ?? build.OutputCharacters,
        Context: build.Context + (event.Delta || ''),
      });
    }
  }

  replaceBuild(build);
  try {
    const response = await apiFetch(`/v1/database/${request.DatabaseId}/context/build/stream`, {
      method: 'POST',
      body: JSON.stringify({ ProviderId: request.ProviderId || null, Prompt: request.Prompt }),
    });

    if (response.status === 401) {
      finish({ Status: 'error', Error: 'Your session has ended. Sign in and try again.' });
    } else if (!response.ok) {
      const data = await response.json();
      finish({ Status: 'error', Error: data.Description || data.Message || 'Context build failed.' });
    } else {
      await readEventStream(response, data => handleEvent(JSON.parse(data)));
      if (build.Status === 'running') throw new Error('The stream ended early.');
    }
  } catch {
    finish({ Status: 'error', Error: 'The connection was lost. The build may still finish on the server, so check the saved context before you run it again.' });
  }

  const finished = build;
  if (finished.Status === 'success') builtListeners.forEach(listener => listener(finished));
  return finished;
}
