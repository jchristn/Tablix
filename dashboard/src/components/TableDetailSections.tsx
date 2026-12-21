import type { ForeignKeyDetail, IndexDetail, TableDetail } from '../types';
import SortableTable, { type SortableColumn } from './SortableTable';

type ColumnRow = TableDetail['Columns'][number];

const columnColumns: SortableColumn<ColumnRow>[] = [
  { Key: 'Column', Label: 'Column', Value: row => row.ColumnName, Render: row => <strong>{row.ColumnName}</strong> },
  { Key: 'Type', Label: 'Type', Value: row => row.DataType, Render: row => <code className="mono-text">{row.DataType}</code> },
  { Key: 'PK', Label: 'PK', Title: 'Primary key', Value: row => (row.IsPrimaryKey ? 'Yes' : '') },
  { Key: 'Nullable', Label: 'Nullable', Value: row => (row.IsNullable ? 'Yes' : '') },
  { Key: 'Default', Label: 'Default', Value: row => row.DefaultValue, Render: row => <span className="muted-text">{row.DefaultValue || ''}</span> },
];

const relationshipColumns: SortableColumn<ForeignKeyDetail>[] = [
  { Key: 'Column', Label: 'Column', Value: row => row.ColumnName, Render: row => <strong>{row.ColumnName}</strong> },
  { Key: 'References', Label: 'References', Value: row => `${row.ReferencedTable}.${row.ReferencedColumn}`, Render: row => <code className="mono-text">{row.ReferencedTable}.{row.ReferencedColumn}</code> },
  { Key: 'Constraint', Label: 'Constraint', Value: row => row.ConstraintName, Render: row => <span className="muted-text">{row.ConstraintName || '-'}</span> },
];

const indexColumns: SortableColumn<IndexDetail>[] = [
  { Key: 'Index', Label: 'Index', Value: row => row.IndexName, Render: row => <strong>{row.IndexName}</strong> },
  { Key: 'Columns', Label: 'Columns', Value: row => row.Columns.join(', '), Render: row => <code className="mono-text">{row.Columns.join(', ')}</code> },
  { Key: 'Unique', Label: 'Unique', Value: row => (row.IsUnique ? 'Yes' : '') },
];

/** Columns, relationships, and indexes of one table, for the table details dialog. */
export default function TableDetailSections({ Table }: { Table: TableDetail }) {
  return (
    <>
      <section className="table-detail-section">
        <h4><span>Columns</span> <span className="count-pill">{Table.Columns.length}</span></h4>
        <div className="table-detail-scroll">
          <SortableTable Columns={columnColumns} Rows={Table.Columns} RowKey={row => row.ColumnName || ''} />
        </div>
      </section>
      {Table.ForeignKeys.length > 0 && (
        <section className="table-detail-section">
          <h4><span>Relationships</span> <span className="count-pill">{Table.ForeignKeys.length}</span></h4>
          <div className="table-detail-scroll">
            <SortableTable Columns={relationshipColumns} Rows={Table.ForeignKeys} RowKey={row => `${row.ConstraintName}-${row.ColumnName}-${row.ReferencedTable}-${row.ReferencedColumn}`} />
          </div>
        </section>
      )}
      {Table.Indexes.length > 0 && (
        <section className="table-detail-section">
          <h4><span>Indexes</span> <span className="count-pill">{Table.Indexes.length}</span></h4>
          <div className="table-detail-scroll">
            <SortableTable Columns={indexColumns} Rows={Table.Indexes} RowKey={row => row.IndexName || row.Columns.join(',')} />
          </div>
        </section>
      )}
    </>
  );
}
