import { useState, type MouseEvent, type ReactNode } from 'react';
import SortHeader from './SortHeader';
import { sortRows, nextSort, type SortState, type SortValue } from '../utils/tableSort';

export interface SortableColumn<T> {
  Key: string;
  Label: string;
  Title?: string;
  Value: (row: T) => SortValue;
  Render?: (row: T) => ReactNode;
}

interface SortableTableProps<T> {
  Columns: SortableColumn<T>[];
  Rows: T[];
  RowKey: (row: T) => string;
  RowTitle?: (row: T) => string;
  OnRowClick?: (row: T, event: MouseEvent<HTMLTableRowElement>) => void;
}

export default function SortableTable<T>({ Columns, Rows, RowKey, RowTitle, OnRowClick }: SortableTableProps<T>) {
  const [sort, setSort] = useState<SortState | null>(null);
  const rows = sortRows(Rows, sort, (row, key) => Columns.find(column => column.Key === key)?.Value(row));

  return (
    <table>
      <thead>
        <tr>
          {Columns.map(column => (
            <SortHeader key={column.Key} Column={column.Key} Title={column.Title} Sort={sort} OnSort={key => setSort(current => nextSort(current, key))}>
              {column.Label}
            </SortHeader>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map(row => (
          <tr
            key={RowKey(row)}
            title={RowTitle?.(row)}
            style={OnRowClick ? { cursor: 'pointer' } : undefined}
            onClick={OnRowClick ? event => OnRowClick(row, event) : undefined}
          >
            {Columns.map(column => <td key={column.Key}>{column.Render ? column.Render(row) : column.Value(row)}</td>)}
          </tr>
        ))}
      </tbody>
    </table>
  );
}
