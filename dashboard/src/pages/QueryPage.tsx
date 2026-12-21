import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { apiFetch } from '../api/client';
import ResultActions from '../components/ResultActions';
import RecordViewModal, { isInteractiveRowClick } from '../components/RecordViewModal';
import type { DatabaseEntry, EnumerationResult, QueryResult, SerializableDataTable, StatementResult } from '../types';

export default function QueryPage() {
  const navigate = useNavigate();
  const [databases, setDatabases] = useState<DatabaseEntry[]>([]);
  const [selectedDb, setSelectedDb] = useState('');
  const [query, setQuery] = useState('');
  const [result, setResult] = useState<QueryResult | null>(null);
  const [viewRow, setViewRow] = useState<QueryResultRowView | null>(null);
  const [error, setError] = useState('');
  const [executing, setExecuting] = useState(false);

  useEffect(() => { loadDatabases(); }, []);

  async function loadDatabases() {
    try {
      const response = await apiFetch('/v1/database?maxResults=1000');
      if (response.status === 401) { navigate('/login'); return; }
      if (response.ok) {
        const data: EnumerationResult<DatabaseEntry> = await response.json();
        setDatabases(data.Objects);
        if (data.Objects.length > 0) setSelectedDb(data.Objects[0].Id);
      }
    } catch {
      setError('Could not connect to server.');
    }
  }

  async function handleExecute(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedDb || !query.trim()) return;

    setExecuting(true);
    setError('');
    setResult(null);

    try {
      const response = await apiFetch(`/v1/database/${selectedDb}/query`, {
        method: 'POST',
        body: JSON.stringify({ Query: query }),
      });

      if (response.status === 401) { navigate('/login'); return; }

      const data = await response.json();
      if (response.ok && data.Success) {
        setResult(data);
      } else if (data.Statements) {
        setError(data.Error || 'Query failed.');
        setResult(data);
      } else {
        const parts = [data.Error, data.Description].filter(Boolean);
        setError(parts.length > 0 ? parts.join(': ') : (data.Message || 'Query failed.'));
      }
    } catch {
      setError('Could not connect to server.');
    } finally {
      setExecuting(false);
    }
  }

  const allowMultiStatement = !!databases.find(db => db.Id === selectedDb)?.AllowMultiStatement;
  const statements = result?.Statements || null;
  const columns = result?.Data?.Columns || [];
  const rows = result?.Data?.Rows || [];
  const resultJson = result ? JSON.stringify(result, null, 2) : '';
  const resultCsv = result ? toCsv(columns.map(column => column.Name), rows) : '';

  return (
    <div>
      <div className="page-header">
        <h2 title="Execute SQL queries against configured databases">Query</h2>
      </div>

      <div className="card" style={{ marginBottom: '16px' }}>
        <form onSubmit={handleExecute}>
          <div className="form-group">
            <label title="Select which database to run the query against">Database</label>
            <select title="Choose a configured database" value={selectedDb} onChange={e => setSelectedDb(e.target.value)}>
              {databases.map(db => (
                <option key={db.Id} value={db.Id}>{db.Id} — {db.DatabaseName || db.Filename || db.Type}</option>
              ))}
            </select>
          </div>

          <div className="form-group">
            <label title={allowMultiStatement ? 'Enter one or more SQL statements separated by semicolons' : 'Enter a single SQL statement to execute'}>SQL Query</label>
            <textarea
              rows={6}
              value={query}
              onChange={e => setQuery(e.target.value)}
              title={allowMultiStatement ? 'Several statements run in order as one transaction, which is rolled back if any of them fails' : 'Single SQL statement'}
              placeholder="SELECT * FROM users LIMIT 10"
            />
            {allowMultiStatement && <p className="muted-text">Several statements run as one transaction and are rolled back if any of them fails.</p>}
          </div>

          <button type="submit" className="btn-primary" title="Execute the query against the selected database" disabled={executing || !selectedDb}>
            {executing ? 'Executing...' : 'Execute'}
          </button>
        </form>
      </div>

      {error && <div className="card"><p className="error-text">{error}</p></div>}

      {result && (
        <div className="card">
          <div className="result-header">
            <div style={{ display: 'flex', gap: '16px' }}>
              <span className="muted-text" title="Number of rows returned by the query">{result.RowsReturned} row(s)</span>
              {result.RowsAffected != null && <span className="muted-text" title="Number of rows affected, as reported by the database">{result.RowsAffected} row(s) affected</span>}
              <span className="muted-text" title="Query execution time in milliseconds">{result.TotalMs.toFixed(1)} ms</span>
            </div>
            <ResultActions jsonText={resultJson} csvText={resultCsv} filenameBase={`${selectedDb}-query-results`} />
          </div>

          {statements
            ? statements.map(statement => <StatementSection key={statement.Index} Statement={statement} RolledBack={!!result.RolledBack} OnRowClick={setViewRow} />)
            : <ResultTable Data={result.Data} OnRowClick={setViewRow} />}
        </div>
      )}

      <RecordViewModal
        Open={viewRow != null}
        Title={`Result Row ${viewRow?.Index || ''}`.trim()}
        Subtitle={selectedDb}
        Rows={viewRow ? viewRow.Columns.map(name => ({ Label: name, Value: viewRow.Row[name] })) : []}
        OnClose={() => setViewRow(null)}
      />
    </div>
  );
}

interface QueryResultRowView {
  Index: number;
  Columns: string[];
  Row: Record<string, unknown>;
}

interface StatementSectionProps {
  Statement: StatementResult;
  RolledBack: boolean;
  OnRowClick: (view: QueryResultRowView) => void;
}

function StatementSection({ Statement, RolledBack, OnRowClick }: StatementSectionProps) {
  return (
    <section style={{ marginTop: '16px' }}>
      <div style={{ display: 'flex', gap: '16px', alignItems: 'center', marginBottom: '8px' }}>
        <strong>{Statement.Index}. {Statement.StatementType}</strong>
        {!Statement.Success
          ? <span className="badge badge-warning">Failed</span>
          : RolledBack
            ? <span className="badge badge-warning" title="This statement ran, then was undone because a later one failed">Rolled back</span>
            : <span className="badge badge-success">OK</span>}
        {Statement.Data && <span className="muted-text">{Statement.RowsReturned} row(s)</span>}
        {Statement.RowsAffected != null && <span className="muted-text">{Statement.RowsAffected} row(s) affected</span>}
        <span className="muted-text">{Statement.TotalMs.toFixed(1)} ms</span>
      </div>
      {Statement.Data && <ResultTable Data={Statement.Data} OnRowClick={OnRowClick} />}
    </section>
  );
}

interface ResultTableProps {
  Data: SerializableDataTable | null;
  OnRowClick: (view: QueryResultRowView) => void;
}

function ResultTable({ Data, OnRowClick }: ResultTableProps) {
  const columns = Data?.Columns || [];
  const rows = Data?.Rows || [];

  return (
    <div style={{ overflowX: 'auto' }}>
      <table style={{ borderCollapse: 'collapse', border: '1px solid var(--border-color)' }}>
        <thead>
          <tr>
            {columns.map(col => (
              <th key={col.Name} title={col.Name + ' (' + col.Type + ')'} style={{ border: '1px solid var(--border-color)' }}>{col.Name}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row, i) => (
            <tr
              key={i}
              title="Click to view result row"
              style={{ cursor: 'pointer' }}
              onClick={event => {
                if (isInteractiveRowClick(event)) return;
                OnRowClick({ Index: i + 1, Columns: columns.map(column => column.Name), Row: row });
              }}
            >
              {columns.map(col => {
                const raw = row[col.Name];
                const isNull = raw === null || raw === undefined;
                const text = isNull ? null : String(raw);
                return (
                  <td key={col.Name} title={isNull ? 'NULL' : text!} style={{
                    fontFamily: 'var(--font-mono)', fontSize: '13px',
                    border: '1px solid var(--border-color)',
                    maxWidth: '280px', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap'
                  }}>
                    {isNull ? <span className="muted-text">NULL</span> : text}
                  </td>
                );
              })}
            </tr>
          ))}
          {rows.length === 0 && (
            <tr><td colSpan={columns.length || 1} className="muted-text" style={{ textAlign: 'center' }}>No rows returned.</td></tr>
          )}
        </tbody>
      </table>
    </div>
  );
}

function toCsv(columns: string[], rows: Record<string, unknown>[]) {
  const lines = [columns.map(escapeCsv).join(',')];
  for (const row of rows) {
    lines.push(columns.map(column => escapeCsv(row[column])).join(','));
  }

  return lines.join('\r\n');
}

function escapeCsv(value: unknown) {
  if (value === null || value === undefined) return '';

  const text = String(value);
  if (/[",\r\n]/.test(text)) {
    return `"${text.replace(/"/g, '""')}"`;
  }

  return text;
}
