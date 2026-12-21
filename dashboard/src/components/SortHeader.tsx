import type { ReactNode } from 'react';
import Icon from './Icon';
import type { SortState } from '../utils/tableSort';

interface SortHeaderProps {
  Column: string;
  Sort: SortState | null;
  OnSort: (key: string) => void;
  Title?: string;
  children: ReactNode;
}

export default function SortHeader({ Column, Sort, OnSort, Title, children }: SortHeaderProps) {
  const direction = Sort?.Key === Column ? Sort.Direction : null;
  return (
    <th title={Title} aria-sort={direction === 'asc' ? 'ascending' : direction === 'desc' ? 'descending' : 'none'}>
      <button type="button" className={`sort-header${direction ? ' active' : ''}`} data-tooltip-key="table.sort" onClick={() => OnSort(Column)}>
        <span>{children}</span>
        <Icon Name={direction === 'asc' ? 'sortUp' : direction === 'desc' ? 'sortDown' : 'sortNone'} Size={14} />
      </button>
    </th>
  );
}
