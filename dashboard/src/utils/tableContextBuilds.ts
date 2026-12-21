import { apiFetchLong } from '../api/client';
import type { BuildTableContextResponse, TableContextRead } from '../types';
import { createStore, useStore } from './store';

export interface TableContextBuildItem {
  TableId: string;
  Name: string;
  Status: 'waiting' | 'running' | 'done' | 'failed';
  StartedAt: number;
  TotalMs: number;
  Error: string;
}

/** One run over the tables of a database. The browser sends one request per table. */
export interface TableContextBatch {
  DatabaseId: string;
  DatabaseName: string;
  ProviderName: string;
  Running: boolean;
  StartedAt: number;
  TotalMs: number;
  Items: TableContextBuildItem[];
}

export interface TableContextBatchRequest {
  DatabaseId: string;
  DatabaseName: string;
  ProviderId: string;
  ProviderName: string;
  Prompt: string;
  Concurrency: number;
  Tables: { TableId: string; Name: string }[];
}

type BuiltListener = (databaseId: string, contexts: TableContextRead[]) => void;

const store = createStore({
  Batches: [] as TableContextBatch[],
  /** Database whose run is on screen, so it needs no notice. */
  WatchedDatabaseId: null as string | null,
});
const builtListeners = new Set<BuiltListener>();

export function useTableContextBatches() {
  return useStore(store);
}

export function useTableContextBatch(databaseId: string) {
  return useTableContextBatches().Batches.find(batch => batch.DatabaseId === databaseId) || null;
}

export function runningTableContextBatch() {
  return store.get().Batches.find(batch => batch.Running) || null;
}

/** Calls the listener after each saved table. Returns the function that stops listening. */
export function onTableContextBuilt(listener: BuiltListener) {
  builtListeners.add(listener);
  return () => { builtListeners.delete(listener); };
}

export function watchTableContextBatch(databaseId: string) {
  store.set({ WatchedDatabaseId: databaseId });
  return () => { if (store.get().WatchedDatabaseId === databaseId) store.set({ WatchedDatabaseId: null }); };
}

/** Forgets a finished run. A running one stays. */
export function dismissTableContextBatch(databaseId: string) {
  store.set({ Batches: store.get().Batches.filter(batch => batch.DatabaseId !== databaseId || batch.Running) });
}

export function countItems(batch: TableContextBatch) {
  const done = batch.Items.filter(item => item.Status === 'done').length;
  const failed = batch.Items.filter(item => item.Status === 'failed').length;
  return { Done: done, Failed: failed, Finished: done + failed, Total: batch.Items.length, Percent: Math.round((done + failed) / Math.max(1, batch.Items.length) * 100) };
}

export async function startTableContextBatch(request: TableContextBatchRequest) {
  if (store.get().Batches.some(batch => batch.DatabaseId === request.DatabaseId && batch.Running)) return;

  let batch: TableContextBatch = {
    DatabaseId: request.DatabaseId,
    DatabaseName: request.DatabaseName,
    ProviderName: request.ProviderName,
    Running: true,
    StartedAt: Date.now(),
    TotalMs: 0,
    Items: request.Tables.map(table => ({ ...table, Status: 'waiting', StartedAt: 0, TotalMs: 0, Error: '' })),
  };

  function update(patch: Partial<TableContextBatch>) {
    batch = { ...batch, ...patch };
    store.set({ Batches: [...store.get().Batches.filter(existing => existing.DatabaseId !== batch.DatabaseId), batch] });
  }

  function updateItem(index: number, patch: Partial<TableContextBuildItem>) {
    update({ Items: batch.Items.map((item, position) => position === index ? { ...item, ...patch } : item) });
  }

  let nextIndex = 0;
  async function worker() {
    while (nextIndex < request.Tables.length) {
      const index = nextIndex++;
      const startedAt = Date.now();
      updateItem(index, { Status: 'running', StartedAt: startedAt });
      try {
        const contexts = await buildTable(request, request.Tables[index].TableId);
        builtListeners.forEach(listener => listener(request.DatabaseId, contexts));
        updateItem(index, { Status: 'done', TotalMs: Date.now() - startedAt });
      } catch (ex) {
        updateItem(index, { Status: 'failed', TotalMs: Date.now() - startedAt, Error: ex instanceof Error ? ex.message : 'Table context generation failed.' });
      }
    }
  }

  update({});
  await Promise.all(Array.from({ length: Math.min(request.Concurrency, request.Tables.length) }, () => worker()));
  update({ Running: false, TotalMs: Date.now() - batch.StartedAt });
}

async function buildTable(request: TableContextBatchRequest, tableId: string) {
  const response = await apiFetchLong(`/v1/database/${request.DatabaseId}/table-context/${tableId}/build`, {
    method: 'POST',
    body: JSON.stringify({ ProviderId: request.ProviderId || null, Prompt: request.Prompt, TableIds: [tableId] }),
  });

  if (response.status === 401) throw new Error('Your session has ended. Sign in and try again.');

  const result: BuildTableContextResponse & { Description?: string } = await response.json();
  if (!response.ok || !result.Success) throw new Error(result.Description || result.Error || 'Table context generation failed.');
  return result.Objects || [];
}
