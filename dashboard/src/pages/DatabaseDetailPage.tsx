import { useEffect, useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import { apiFetch, apiFetchLong } from '../api/client';
import BuildContextModal from '../components/BuildContextModal';
import ButtonBusyContent from '../components/ButtonBusyContent';
import ClipboardButton from '../components/ClipboardButton';
import ConfirmDialog from '../components/ConfirmDialog';
import CrawlStatusModal from '../components/CrawlStatusModal';
import DatabaseFormModal from '../components/DatabaseFormModal';
import IntelligencePanel from '../components/IntelligencePanel';
import RecordViewModal, { isInteractiveRowClick, type RecordViewRow } from '../components/RecordViewModal';
import RefreshButton from '../components/RefreshButton';
import SortableTable, { type SortableColumn } from '../components/SortableTable';
import StatusModal from '../components/StatusModal';
import { dismissContextBuild, onContextBuilt, useContextBuild } from '../utils/contextBuilds';
import { formatElapsed } from '../utils/format';
import { createTableContextDrafts, mergeTableContextDrafts } from '../utils/tableContextDrafts';
import type {
  BuildTableContextResponse,
  ChatOptionsResponse,
  ContextUpdateRequest,
  ContextUpdateResponse,
  CrawlProgressEvent,
  DatabaseDetail,
  DatabaseConnectivityTestResponse,
  DatabaseIntelligenceResponse,
  ModelProviderSummary,
  TableDetail,
  TableContextRead,
} from '../types';

interface ParsedSseFrame {
  event: string;
  data: string;
}

export default function DatabaseDetailPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [detail, setDetail] = useState<DatabaseDetail | null>(null);
  const [error, setError] = useState('');
  const [crawling, setCrawling] = useState(false);
  const [crawlEvents, setCrawlEvents] = useState<CrawlProgressEvent[]>([]);
  const [contextDraft, setContextDraft] = useState('');
  const [editingContext, setEditingContext] = useState(false);
  const [savingContext, setSavingContext] = useState(false);
  const [contextError, setContextError] = useState('');
  const [contextMessage, setContextMessage] = useState('');
  const [providers, setProviders] = useState<ModelProviderSummary[]>([]);
  const [defaultProviderId, setDefaultProviderId] = useState('');
  const [overwriteTable, setOverwriteTable] = useState<TableDetail | null>(null);
  const [buildContextOpen, setBuildContextOpen] = useState(false);
  const [connectionTest, setConnectionTest] = useState<DatabaseConnectivityTestResponse | null>(null);
  const [testingConnection, setTestingConnection] = useState(false);
  const [tableContextDrafts, setTableContextDrafts] = useState<Record<string, string>>({});
  const [savingTableContext, setSavingTableContext] = useState<string | null>(null);
  const [buildingTableContext, setBuildingTableContext] = useState<string | null>(null);
  const [viewRecord, setViewRecord] = useState<DetailViewRecord | null>(null);
  const [deleteOpen, setDeleteOpen] = useState(false);
  const [deleteBusy, setDeleteBusy] = useState(false);
  const [editOpen, setEditOpen] = useState(false);
  const [intelligence, setIntelligence] = useState<DatabaseIntelligenceResponse | null>(null);
  const [intelligenceError, setIntelligenceError] = useState('');

  const [refreshing, setRefreshing] = useState(false);
  const [crawlOpen, setCrawlOpen] = useState(false);
  const contextBuilding = useContextBuild(id)?.Status === 'running';

  useEffect(() => { loadDetail(); }, [id]);
  useEffect(() => { loadChatOptions(); }, []);
  useEffect(() => onContextBuilt(build => {
    if (build.DatabaseId !== detail?.DatabaseId) return;

    setDetail(previous => previous ? { ...previous, Context: build.Context } : previous);
    // A build can finish in the background while the user is editing, so their draft stays.
    if (!editingContext) setContextDraft(build.Context);
    setContextMessage('Context built and saved.');
    loadIntelligence(build.DatabaseId);
  }));

  async function loadDetail() {
    try {
      const response = await apiFetch(`/v1/database/${id}`);
      if (response.status === 401) { navigate('/login'); return; }
      if (response.status === 404) { setError('Database not found.'); return; }
      const data: DatabaseDetail = await response.json();
      setTableContextDrafts(drafts => mergeTableContextDrafts(detail, drafts, data));
      setDetail(data);
      if (!editingContext) setContextDraft(data.Context || '');
      loadIntelligence(data.DatabaseId);
      setError('');
    } catch {
      setError('Could not connect to server.');
    }
  }

  async function refreshDetail() {
    setRefreshing(true);
    await loadDetail();
    setRefreshing(false);
  }

  async function loadIntelligence(databaseId: string) {
    setIntelligenceError('');
    try {
      const response = await apiFetch(`/v1/database/${databaseId}/intelligence`);
      if (response.status === 401) { navigate('/login'); return; }
      if (!response.ok) {
        setIntelligenceError('Failed to load database intelligence.');
        return;
      }

      const data: DatabaseIntelligenceResponse = await response.json();
      setIntelligence(data);
    } catch {
      setIntelligenceError('Could not load database intelligence.');
    }
  }

  async function loadChatOptions() {
    try {
      const response = await apiFetch('/v1/chat/options');
      if (!response.ok) return;

      const data: ChatOptionsResponse = await response.json();
      setProviders(data.Providers || []);
      setDefaultProviderId(selectAvailableProviderId(data));
    } catch {
      // Chat options are optional for database detail rendering.
    }
  }

  async function handleCrawl() {
    setCrawling(true);
    setCrawlEvents([]);
    setCrawlOpen(true);
    let finished = false;
    try {
      const response = await apiFetch(`/v1/database/${id}/crawl/stream`, { method: 'POST' });
      if (response.status === 401) { navigate('/login'); return; }
      if (!response.ok) {
        const message = await response.text();
        setError(message || 'Crawl failed.');
        return;
      }

      if (!response.body) {
        setError('Crawl stream was not available.');
        return;
      }

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';
      let doneReading = false;

      while (!doneReading) {
        const result = await reader.read();
        doneReading = result.done;
        if (result.value) {
          buffer += decoder.decode(result.value, { stream: !doneReading });
          const frames = buffer.split('\n\n');
          buffer = frames.pop() || '';
          frames.forEach(frame => { finished = handleCrawlFrame(frame) || finished; });
        }
      }

      if (buffer.trim()) finished = handleCrawlFrame(buffer) || finished;
      if (!finished) setError('The connection closed before the crawl finished.');
    } catch {
      setError('Could not connect to server.');
    } finally {
      setCrawling(false);
    }
  }

  /** Returns whether this frame ends the crawl. */
  function handleCrawlFrame(frame: string) {
    const parsed = parseSseFrame(frame);
    if (!parsed.data) return false;

    const event: CrawlProgressEvent = JSON.parse(parsed.data);
    setCrawlEvents(previous => [...previous, event]);

    if (event.Detail) {
      setDetail(event.Detail);
      setTableContextDrafts(createTableContextDrafts(event.Detail));
      if (!editingContext) {
        setContextDraft(event.Detail.Context || '');
      }
    }

    if (event.Terminal && event.DatabaseId) {
      loadIntelligence(event.DatabaseId);
    }

    return event.Terminal;
  }

  function parseSseFrame(frame: string): ParsedSseFrame {
    const lines = frame.replace(/\r/g, '').split('\n');
    const dataLines: string[] = [];
    let eventName = 'message';

    lines.forEach(line => {
      if (line.startsWith('event:')) {
        eventName = line.slice(6).trim();
      } else if (line.startsWith('data:')) {
        dataLines.push(line.slice(5).trimStart());
      }
    });

    return {
      event: eventName,
      data: dataLines.join('\n'),
    };
  }

  async function handleDelete() {
    setDeleteBusy(true);
    try {
      const response = await apiFetch(`/v1/database/${id}`, { method: 'DELETE' });
      if (response.status === 401) { navigate('/login'); return; }
      if (!response.ok) {
        const message = await response.text();
        setError(message || 'Failed to delete database.');
        return;
      }
      navigate('/');
    } finally {
      setDeleteBusy(false);
    }
  }

  function handleStartContextEdit() {
    setContextDraft(detail?.Context || '');
    setEditingContext(true);
    setContextError('');
    setContextMessage('');
  }

  function handleCancelContextEdit() {
    setContextDraft(detail?.Context || '');
    setEditingContext(false);
    setContextError('');
    setContextMessage('');
  }

  async function handleSaveContext() {
    setSavingContext(true);
    setContextError('');
    setContextMessage('');

    const payload: ContextUpdateRequest = {
      Context: contextDraft.trim().length > 0 ? contextDraft : null,
      Mode: 'replace',
    };

    try {
      const response = await apiFetch(`/v1/database/${id}/context`, {
        method: 'POST',
        body: JSON.stringify(payload),
      });

      if (response.status === 401) {
        navigate('/login');
        return;
      }

      if (!response.ok) {
        const message = await response.text();
        setContextError(message || 'Failed to save context.');
        return;
      }

      const result: ContextUpdateResponse = await response.json();
      setDetail(previous => previous ? { ...previous, Context: result.Context } : previous);
      setContextDraft(result.Context || '');
      setEditingContext(false);
      setContextMessage('Context saved.');
      if (detail?.DatabaseId) loadIntelligence(detail.DatabaseId);
    } catch {
      setContextError('Could not connect to server.');
    } finally {
      setSavingContext(false);
    }
  }

  function openBuildContext() {
    dismissContextBuild(id || '');
    setBuildContextOpen(true);
  }

  async function handleTestConnection() {
    setTestingConnection(true);
    setConnectionTest(null);
    setError('');

    try {
      const response = await apiFetch(`/v1/database/${id}/test`, { method: 'POST' });
      if (response.status === 401) { navigate('/login'); return; }
      const result: DatabaseConnectivityTestResponse = await response.json();
      setConnectionTest(result);
    } catch {
      setConnectionTest({ Success: false, DatabaseId: id || null, Message: null, Error: 'Could not connect to server.', TotalMs: 0 });
    } finally {
      setTestingConnection(false);
    }
  }

  async function handleSaveTableContext(table: TableDetail) {
    const tableId = table.TableId;
    if (!tableId) return;

    setSavingTableContext(tableId);
    setError('');

    try {
      const response = await apiFetch(`/v1/database/${detail?.DatabaseId}/table-context/${tableId}`, {
        method: 'PUT',
        body: JSON.stringify({
          Context: (tableContextDrafts[tableId] || '').trim() || null,
          Mode: 'replace',
          Source: 'user',
        }),
      });

      if (response.status === 401) { navigate('/login'); return; }
      if (!response.ok) {
        const message = await response.text();
        setError(message || 'Failed to save table context.');
        return;
      }

      const updated: TableContextRead = await response.json();
      setDetail(previous => {
        if (!previous) return previous;
        return {
          ...previous,
          Tables: previous.Tables.map(existing => existing.TableId === tableId ? { ...existing, Context: updated.Context } : existing),
        };
      });
      if (detail?.DatabaseId) loadIntelligence(detail.DatabaseId);
      setMessageForTable(tableId, 'Saved');
    } catch {
      setError('Could not connect to server.');
    } finally {
      setSavingTableContext(null);
    }
  }

  function requestTableBuild(table: TableDetail) {
    // The editor may hold text that was not saved yet. The build replaces that as well.
    if (table.Context?.trim() || (table.TableId && tableContextDrafts[table.TableId]?.trim())) setOverwriteTable(table);
    else void handleBuildTableContext(table);
  }

  async function handleBuildTableContext(table: TableDetail) {
    const tableId = table.TableId;
    if (!tableId || !detail) return;

    setOverwriteTable(null);
    setBuildingTableContext(tableId);
    setError('');

    try {
      const response = await apiFetchLong(`/v1/database/${detail.DatabaseId}/table-context/${tableId}/build`, {
        method: 'POST',
        body: JSON.stringify({
          ProviderId: defaultProviderId || providers[0]?.Id || null,
          Prompt: defaultTableContextPrompt(detail, table),
          TableIds: [tableId],
        }),
      });

      if (response.status === 401) { navigate('/login'); return; }
      const result: BuildTableContextResponse = await response.json();
      if (!response.ok || !result.Success) {
        setError(result.Error || 'Failed to build table context.');
        return;
      }

      const updated = result.Objects.find(context => context.TableId === tableId);
      if (!updated) {
        setError('Provider did not return table context.');
        return;
      }

      setTableContextDrafts(previous => ({ ...previous, [tableId]: updated.Context || '' }));
      setDetail(previous => {
        if (!previous) return previous;
        return {
          ...previous,
          Tables: previous.Tables.map(existing => existing.TableId === tableId ? { ...existing, Context: updated.Context } : existing),
        };
      });
      if (detail.DatabaseId) loadIntelligence(detail.DatabaseId);
      setMessageForTable(tableId, 'Built');
    } catch {
      setError('Could not connect to server.');
    } finally {
      setBuildingTableContext(null);
    }
  }

  function setMessageForTable(tableId: string, value: string) {
    const key = `table_context_${tableId}`;
    sessionStorage.setItem(key, value);
    window.setTimeout(() => sessionStorage.removeItem(key), 1500);
  }

  function openDetailRecord(title: string, rows: RecordViewRow[], event: React.MouseEvent<HTMLTableRowElement>) {
    if (isInteractiveRowClick(event)) return;
    setViewRecord({ Title: title, Rows: rows });
  }

  if (!detail) return error ? <p className="error-text">{error}</p> : <p className="muted-text">Loading...</p>;

  return (
    <div>
      <div className="page-header">
        <div className="detail-title-row">
          <button
            type="button"
            className="icon-action"
            title="Back to database list"
            aria-label="Back to database list"
            onClick={() => navigate('/')}
          >
            <BackIcon />
          </button>
          <h2 title="Database entry details and schema geometry">{detail.DatabaseName || detail.DatabaseId}</h2>
        </div>
        <div className="page-actions">
          <button className="btn-primary" title="Re-discover tables, columns, foreign keys, and indexes" onClick={handleCrawl} disabled={crawling}>
            {crawling ? 'Crawling...' : 'Crawl'}
          </button>
          <button
            className="btn-secondary"
            title={detail.IsCrawled ? 'Generate and save database context from the last successful crawl' : 'Crawl this database before building context'}
            onClick={openBuildContext}
            disabled={!detail.IsCrawled || providers.length === 0}
          >
            {contextBuilding ? 'Building...' : 'Build Context'}
          </button>
          <button className="btn-secondary" title="Validate this saved database connection" onClick={handleTestConnection} disabled={testingConnection}>
            {testingConnection ? 'Testing...' : 'Test'}
          </button>
          <button className="btn-secondary" title="Edit this database entry's connection settings and context" onClick={() => setEditOpen(true)}>Edit</button>
          <button className="btn-danger" title="Permanently remove this database entry from the configuration" onClick={() => setDeleteOpen(true)}>Delete</button>
        </div>
      </div>

      <DatabaseFormModal
        Open={editOpen}
        DatabaseId={id}
        OnClose={() => setEditOpen(false)}
        OnSaved={() => { setEditOpen(false); loadDetail(); }}
      />

      <ConfirmDialog
        Open={deleteOpen}
        Title="Delete Database"
        Message={`Delete database '${detail.Name || detail.DatabaseName || detail.DatabaseId}'? Saved crawl metadata and context for this connection will be removed.`}
        ConfirmLabel="Delete"
        Busy={deleteBusy}
        Danger={true}
        OnConfirm={handleDelete}
        OnCancel={() => !deleteBusy && setDeleteOpen(false)}
      />

      <ConfirmDialog
        Open={overwriteTable != null}
        Title="Overwrite existing context?"
        Message="Existing context, including anything you wrote, will be overwritten."
        ConfirmLabel="Build Context"
        OnConfirm={() => { if (overwriteTable) void handleBuildTableContext(overwriteTable); }}
        OnCancel={() => setOverwriteTable(null)}
      />

      {buildContextOpen && (
        <BuildContextModal
          DatabaseId={detail.DatabaseId}
          DatabaseName={detail.Name || detail.DatabaseId}
          DefaultPrompt={defaultContextPrompt(detail)}
          DefaultProviderId={defaultProviderId}
          Providers={providers}
          HasContext={Boolean(detail.Context?.trim())}
          OnClose={() => setBuildContextOpen(false)}
        />
      )}

      {crawlOpen && !error && (
        <CrawlStatusModal Events={crawlEvents} OnClose={() => setCrawlOpen(false)} />
      )}

      <StatusModal
        Open={testingConnection || connectionTest != null}
        Tone={testingConnection ? 'busy' : connectionTest?.Success ? 'success' : 'error'}
        Title={testingConnection ? 'Testing Connection' : connectionTest?.Success ? 'Connection test succeeded' : 'Connection test failed'}
        Subtitle={detail.Name || detail.DatabaseId}
        Message={testingConnection ? 'Connecting to the database with the saved settings.' : connectionTest?.Message || connectionTest?.Error}
        Facts={connectionTest ? [{ Label: 'Elapsed', Value: formatElapsed(connectionTest.TotalMs) }] : []}
        OnClose={() => { if (!testingConnection) setConnectionTest(null); }}
      />

      <StatusModal
        Open={error !== ''}
        Tone="error"
        Title="Request failed"
        Subtitle={detail.Name || detail.DatabaseId}
        Message={error}
        OnClose={() => { setError(''); setCrawlOpen(false); }}
      />

      <div className="card" style={{ marginBottom: '16px' }}>
        <table className="detail-facts-table">
          <tbody>
            <tr><td title="Unique identifier for this database entry">ID</td><td>{detail.DatabaseId}</td></tr>
            {detail.Name && <tr><td title="Human-readable display name">Name</td><td>{detail.Name}</td></tr>}
            <tr><td title="Database engine type">Type</td><td>{detail.Type}</td></tr>
            {detail.Type === 'Sqlite' ? (
              <tr><td title="Path to the SQLite database file">Filename</td><td>{detail.Filename || '-'}</td></tr>
            ) : (
              <>
                <tr><td title="Database server host and port">Host</td><td>{detail.Hostname ? `${detail.Hostname}${detail.Port ? ':' + detail.Port : ''}` : '-'}</td></tr>
                <tr><td title="Database name on the server">Database</td><td>{detail.DatabaseName || '-'}</td></tr>
                <tr><td title="Database schema name">Schema</td><td>{detail.Schema || '-'}</td></tr>
                <tr>
                  <td title="Whether a username is configured">User</td>
                  <td>{detail.HasUser ? <span className="badge badge-success">Configured</span> : <span className="muted-text">Not set</span>}</td>
                </tr>
                <tr>
                  <td title="Whether a password is configured">Password</td>
                  <td>{detail.HasPassword ? <span className="badge badge-success">Configured</span> : <span className="muted-text">Not set</span>}</td>
                </tr>
              </>
            )}
            <tr>
              <td title="SQL statement types permitted for this database">Allowed Queries</td>
              <td>
                {detail.AllowedQueries && detail.AllowedQueries.length > 0
                  ? <div className="chip-row">{detail.AllowedQueries.map(query => <span key={query} className="chip">{query}</span>)}</div>
                  : <span className="muted-text">None configured</span>}
              </td>
            </tr>
            <tr>
              <td title="Whether the Query page and REST API may run several statements as one transaction">Multi-Statement Queries</td>
              <td>{detail.AllowMultiStatement ? <span className="badge badge-warning">Allowed</span> : <span className="muted-text">Not allowed</span>}</td>
            </tr>
            <tr>
              <td title="Whether the schema has been successfully crawled">Status</td>
              <td>
                {detail.IsCrawled
                  ? <span className="badge badge-success" title="Schema geometry has been successfully discovered">Crawled</span>
                  : <span className="badge badge-warning" title="Schema crawl has not completed - geometry may be unavailable">Degraded</span>
                }
              </td>
            </tr>
            {detail.CrawledUtc && <tr><td title="Timestamp of the last successful crawl">Last Crawl</td><td>{new Date(detail.CrawledUtc).toLocaleString()}</td></tr>}
            {detail.CrawlError && <tr><td title="Error from the last crawl attempt">Error</td><td className="error-text">{detail.CrawlError}</td></tr>}
          </tbody>
        </table>
      </div>

      {intelligence && (
        <IntelligencePanel Intelligence={intelligence} />
      )}
      {intelligenceError && <p className="error-text" style={{ marginBottom: '16px' }}>{intelligenceError}</p>}

      <div className="card" style={{ marginBottom: '16px' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '12px', marginBottom: '10px' }}>
          <h3 title="User-supplied description of the database for AI agents" style={{ fontSize: '14px', margin: 0, color: 'var(--text-secondary)' }}>Context</h3>
          {!editingContext && (
            <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
              <ClipboardButton text={detail.Context || ''} title="Copy database context" label="Copy database context" />
              <button className="btn-secondary" title="Edit the context stored in server settings" onClick={handleStartContextEdit}>Edit Context</button>
            </div>
          )}
        </div>

        {editingContext ? (
          <>
            <textarea
              title="Context stored for this database"
              rows={8}
              value={contextDraft}
              onChange={event => setContextDraft(event.target.value)}
              placeholder="Describe the database, important tables, declared relationships, inferred relationships, and common query patterns."
              style={{ fontFamily: 'var(--font-mono)', fontSize: '13px', marginBottom: '10px' }}
            />
            {contextError && <p className="error-text" style={{ marginBottom: '10px' }}>{contextError}</p>}
            <div style={{ display: 'flex', gap: '8px' }}>
              <button className="btn-primary" title="Save context to server settings" onClick={handleSaveContext} disabled={savingContext}>
                {savingContext ? 'Saving...' : 'Save Context'}
              </button>
              <button className="btn-secondary" title="Discard context edits" onClick={handleCancelContextEdit} disabled={savingContext}>Cancel</button>
            </div>
          </>
        ) : (
          <>
            {detail.Context
              ? <pre className="database-context-display">{detail.Context}</pre>
              : <p className="muted-text" style={{ marginBottom: contextMessage ? '8px' : 0 }}>No context saved.</p>
            }
            {contextMessage && <p className="muted-text" style={{ margin: 0 }}>{contextMessage}</p>}
          </>
        )}
      </div>

      {detail.Tables.length > 0 && (
        <div>
          <h3 title="Tables discovered by the schema crawler" style={{ fontSize: '16px', marginBottom: '12px' }}>Tables ({detail.Tables.length})</h3>
          {detail.Tables.map(table => (
            <div key={table.TableId || table.TableName} className="card" style={{ marginBottom: '12px' }}>
              <div className="table-card-header">
                <h4 title="Fully qualified table name">{table.SchemaName}.{table.TableName}</h4>
                <RefreshButton OnRefresh={refreshDetail} Busy={refreshing} />
              </div>
              <div className="table-context-editor">
                <div className="table-context-header">
                  <span className="muted-text">Table Context</span>
                  <div className="table-context-actions">
                    <ClipboardButton text={table.Context || ''} title="Copy table context" label="Copy table context" />
                    <button
                      className="btn-secondary compact-button table-build-action"
                      onClick={() => requestTableBuild(table)}
                      disabled={!table.TableId || providers.length === 0 || buildingTableContext === table.TableId}
                      title={buildingTableContext === table.TableId ? 'Building table context' : 'Build table context'}
                    >
                      <ButtonBusyContent Busy={buildingTableContext === table.TableId} Label="Build" BusyLabel="Building table context" />
                    </button>
                    <button
                      className="btn-secondary compact-button"
                      onClick={() => handleSaveTableContext(table)}
                      disabled={!table.TableId || savingTableContext === table.TableId}
                    >
                      {savingTableContext === table.TableId ? 'Saving...' : 'Save'}
                    </button>
                  </div>
                </div>
                <textarea
                  rows={3}
                  value={table.TableId ? tableContextDrafts[table.TableId] || '' : ''}
                  onChange={event => table.TableId && setTableContextDrafts(previous => ({ ...previous, [table.TableId as string]: event.target.value }))}
                  placeholder="Add table-specific context, important columns, join guidance, caveats, and common filters."
                  disabled={!table.TableId}
                />
              </div>
              <SortableTable
                Columns={columnColumns}
                Rows={table.Columns}
                RowKey={col => col.ColumnName || ''}
                RowTitle={col => col.ColumnName + ' (' + col.DataType + ')'}
                OnRowClick={(col, event) => openDetailRecord(`${table.SchemaName}.${table.TableName}.${col.ColumnName}`, [
                  { Label: 'Table', Value: `${table.SchemaName}.${table.TableName}` },
                  { Label: 'Column', Value: col.ColumnName },
                  { Label: 'Type', Value: col.DataType },
                  { Label: 'Primary Key', Value: col.IsPrimaryKey },
                  { Label: 'Nullable', Value: col.IsNullable },
                  { Label: 'Default', Value: col.DefaultValue },
                  { Label: 'Max Length', Value: col.MaxLength },
                ], event)}
              />

              {table.ForeignKeys.length > 0 && (
                <div style={{ marginTop: '8px' }}>
                  <span className="muted-text" title="Foreign key relationships from this table to other tables" style={{ fontSize: '12px' }}>
                    FK: {table.ForeignKeys.map(fk => `${fk.ColumnName} -> ${fk.ReferencedTable}.${fk.ReferencedColumn}`).join(', ')}
                  </span>
                </div>
              )}

              {table.Indexes.length > 0 && (
                <div style={{ marginTop: '4px' }}>
                  <span className="muted-text" title="Indexes defined on this table" style={{ fontSize: '12px' }}>
                    Indexes: {table.Indexes.map(idx => `${idx.IndexName} (${idx.Columns.join(', ')}${idx.IsUnique ? ', unique' : ''})`).join(', ')}
                  </span>
                </div>
              )}
            </div>
          ))}
        </div>
      )}

      <RecordViewModal
        Open={viewRecord != null}
        Title={viewRecord?.Title || 'Record'}
        Rows={viewRecord?.Rows || []}
        OnClose={() => setViewRecord(null)}
      />
    </div>
  );
}

interface DetailViewRecord {
  Title: string;
  Rows: RecordViewRow[];
}

const columnColumns: SortableColumn<TableDetail['Columns'][number]>[] = [
  { Key: 'Column', Label: 'Column', Title: 'Column name', Value: col => col.ColumnName },
  { Key: 'Type', Label: 'Type', Title: 'Column data type', Value: col => col.DataType, Render: col => <code className="mono-text">{col.DataType}</code> },
  { Key: 'PK', Label: 'PK', Title: 'Primary key', Value: col => (col.IsPrimaryKey ? 'Yes' : '') },
  { Key: 'Nullable', Label: 'Nullable', Title: 'Whether the column accepts null values', Value: col => (col.IsNullable ? 'Yes' : '') },
  { Key: 'Default', Label: 'Default', Title: 'Default value expression', Value: col => col.DefaultValue, Render: col => <span className="muted-text">{col.DefaultValue || ''}</span> },
];

function defaultContextPrompt(detail: DatabaseDetail) {
  const name = detail.Name || detail.DatabaseName || detail.Filename || detail.DatabaseId;
  return `Analyze the last successful crawl for ${name} and produce concise, durable context for future database chat and MCP usage.

Include:
- The likely purpose of the database when inferable from table and column names.
- Major entities and workflow groupings.
- Declared relationships and clearly labeled inferred relationships.
- Important naming conventions, key columns, and join paths.
- Safe query guidance that respects the configured allowed query types.

Do not include credentials, secrets, raw result rows, or unrelated commentary.`;
}

function defaultTableContextPrompt(detail: DatabaseDetail, table: TableDetail) {
  const databaseName = detail.Name || detail.DatabaseName || detail.Filename || detail.DatabaseId;
  return `Generate durable context for ${table.SchemaName}.${table.TableName} in ${databaseName}. Include the table purpose, key columns, primary key, relationships and join paths, common filters, caveats, and how this table is typically used. Clearly label inferred relationships and do not include secrets or raw data.`;
}

function selectAvailableProviderId(options: ChatOptionsResponse) {
  if (options.DefaultProviderId && options.Providers.some(provider => provider.Id === options.DefaultProviderId)) {
    return options.DefaultProviderId;
  }

  return options.Providers[0]?.Id || '';
}

function BackIcon() {
  return (
    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="m12 19-7-7 7-7" />
      <path d="M19 12H5" />
    </svg>
  );
}
