import type { DatabaseDetail } from '../types';

export function createTableContextDrafts(detail: DatabaseDetail) {
  const drafts: Record<string, string> = {};
  detail.Tables.forEach(table => {
    if (table.TableId) drafts[table.TableId] = table.Context || '';
  });
  return drafts;
}

/** Take the saved contexts from a reload, but keep any text the user has typed and not saved. */
export function mergeTableContextDrafts(previous: DatabaseDetail | null, drafts: Record<string, string>, latest: DatabaseDetail) {
  const merged = createTableContextDrafts(latest);
  if (!previous || previous.DatabaseId !== latest.DatabaseId) return merged;

  const saved = createTableContextDrafts(previous);
  Object.keys(merged).forEach(tableId => {
    if (drafts[tableId] !== undefined && drafts[tableId] !== saved[tableId]) merged[tableId] = drafts[tableId];
  });
  return merged;
}
