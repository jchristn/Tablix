import { useEffect, useRef } from 'react';
import type { CrawlProgressEvent } from '../types';
import { formatElapsed } from '../utils/format';
import ProgressBar from './ProgressBar';

/** Live crawl progress. The dialog keeps one size: long text is cut or scrolls, and every fact always has its place. */
export default function CrawlStatusModal({ Events, OnClose }: { Events: CrawlProgressEvent[]; OnClose: () => void }) {
  const logRef = useRef<HTMLDivElement | null>(null);
  const latest = Events[Events.length - 1];
  const percent = Math.max(0, Math.min(100, latest?.Percent ?? 0));
  const failed = latest?.EventType === 'failed';
  const completed = latest?.EventType === 'completed';
  const running = !failed && !completed;
  const message = latest?.Message || 'Preparing crawl.';

  // Not every event carries every fact, so show the last known value.
  const tableCount = lastKnown(Events, event => event.TableCount);
  const tableIndex = lastKnown(Events, event => event.TableIndex);
  const relationshipCount = lastKnown(Events, event => event.RelationshipCount);
  const tables = tableCount == null ? '-' : running ? `${tableIndex ?? 0} / ${tableCount}` : String(tableCount);
  const currentTable = (running && lastKnown(Events, event => event.TableName)) || '-';

  useEffect(() => {
    if (logRef.current) logRef.current.scrollTop = logRef.current.scrollHeight;
  }, [Events.length]);

  return (
    <div className="modal-backdrop status-backdrop" role="presentation" onClick={OnClose}>
      <div
        className="modal-panel crawl-status-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="crawl-status-title"
        aria-busy={running}
        onClick={event => event.stopPropagation()}
        onKeyDown={event => { if (event.key === 'Escape') OnClose(); }}
      >
        <div className="modal-header">
          <div className="crawl-status-heading">
            <h3 id="crawl-status-title" title="Current schema crawl status">Crawl Status</h3>
            <p className={failed ? 'error-text' : 'muted-text'} title={message}>{message}</p>
          </div>
          <span className={failed ? 'badge badge-danger' : completed ? 'badge badge-success' : 'badge badge-warning'} title="Latest crawl event state">
            {failed ? 'Failed' : completed ? 'Complete' : 'Running'}
          </span>
        </div>

        <ProgressBar Label="Crawl Status" Percent={percent} Failed={failed} />

        <dl className="crawl-status-facts">
          <div><dt>Elapsed</dt><dd>{formatElapsed(latest?.TotalMs || 0)}</dd></div>
          <div><dt>Tables</dt><dd>{tables}</dd></div>
          <div><dt>Relationships</dt><dd>{relationshipCount ?? '-'}</dd></div>
          <div><dt>Current table</dt><dd data-i18n-skip="true" title={currentTable}>{currentTable}</dd></div>
        </dl>

        <div className="crawl-event-log" ref={logRef}>
          {Events.map((event, index) => (
            <div key={`${event.Stage}-${index}`} className="crawl-event">
              <span className="muted-text">{event.Percent}%</span>
              <span>
                {event.Message}
                {event.TableIndex != null && event.TableCount != null && ` (${event.TableIndex}/${event.TableCount})`}
              </span>
            </div>
          ))}
          {latest?.Error && <p className="error-text" title="Crawl error">{latest.Error}</p>}
        </div>

        <div className="modal-actions">
          <span className="muted-text crawl-status-note" style={{ visibility: running ? 'visible' : 'hidden' }}>The crawl continues if you close this dialog.</span>
          <button type="button" className="btn-secondary" onClick={OnClose} autoFocus>Close</button>
        </div>
      </div>
    </div>
  );
}

function lastKnown<T>(events: CrawlProgressEvent[], select: (event: CrawlProgressEvent) => T | null | undefined): T | null {
  for (let index = events.length - 1; index >= 0; index--) {
    const value = select(events[index]);
    if (value != null) return value;
  }

  return null;
}
