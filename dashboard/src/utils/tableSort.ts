import { useMemo, useState } from 'react';

export type SortDirection = 'asc' | 'desc';

export interface SortState {
  Key: string;
  Direction: SortDirection;
}

export type SortValue = string | number | boolean | null | undefined;

const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

/** First click sorts ascending, the second descending, the third restores the original order. */
export function nextSort(current: SortState | null, key: string): SortState | null {
  if (current?.Key !== key) return { Key: key, Direction: 'asc' };
  return current.Direction === 'asc' ? { Key: key, Direction: 'desc' } : null;
}

function isEmpty(value: unknown) {
  return value === null || value === undefined || value === '';
}

function toNumber(value: unknown): number | null {
  if (typeof value === 'number') return Number.isNaN(value) ? null : value;
  if (typeof value === 'boolean') return value ? 1 : 0;
  if (typeof value === 'string' && /^\s*[-+]?(\d+\.?\d*|\.\d+)(e[-+]?\d+)?\s*$/i.test(value)) return Number(value);
  return null;
}

/** Numbers sort by value and before text. Empty values are placed last by sortRows in either direction. */
export function compareValues(left: unknown, right: unknown) {
  const leftNumber = toNumber(left);
  const rightNumber = toNumber(right);
  if (leftNumber !== null && rightNumber !== null) return leftNumber - rightNumber;
  if (leftNumber !== null) return -1;
  if (rightNumber !== null) return 1;
  return collator.compare(String(left), String(right));
}

export function sortRows<T>(rows: T[], sort: SortState | null, valueOf: (row: T, key: string) => unknown): T[] {
  if (!sort) return rows;
  const sign = sort.Direction === 'asc' ? 1 : -1;
  return rows
    .map(row => ({ Row: row, Value: valueOf(row, sort.Key) }))
    .sort((left, right) => {
      const leftEmpty = isEmpty(left.Value);
      const rightEmpty = isEmpty(right.Value);
      if (leftEmpty || rightEmpty) return Number(leftEmpty) - Number(rightEmpty);
      return sign * compareValues(left.Value, right.Value);
    })
    .map(item => item.Row);
}

/** Pass a valueOf defined outside the component so that rows are only sorted again when something changed. */
export function useTableSort<T>(rows: T[], valueOf: (row: T, key: string) => unknown) {
  const [sort, setSort] = useState<SortState | null>(null);
  const sorted = useMemo(() => sortRows(rows, sort, valueOf), [rows, sort, valueOf]);
  return { Rows: sorted, Sort: sort, OnSort: (key: string) => setSort(current => nextSort(current, key)) };
}
