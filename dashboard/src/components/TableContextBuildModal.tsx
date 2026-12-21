import { useEffect, useRef } from 'react';
import { formatClock, formatElapsed } from '../utils/format';
import { countItems, dismissTableContextBatch, watchTableContextBatch, type TableContextBatch } from '../utils/tableContextBuilds';
import { useNow } from '../utils/useNow';
import Icon from './Icon';
import ProgressBar from './ProgressBar';

/** Progress and outcome of a run over the tables of a database. */
export default function TableContextBuildModal({ Batch, OnClose }: { Batch: TableContextBatch; OnClose: () => void }) {
  const listRef = useRef<HTMLUListElement | null>(null);
  const now = useNow(Batch.Running);
  const counts = countItems(Batch);
  const elapsedMs = Batch.Running ? now - Batch.StartedAt : Batch.TotalMs;
  const timeLeft = Batch.Running && counts.Finished > 0 ? `~${formatClock(elapsedMs / counts.Finished * (counts.Total - counts.Finished))}` : '-';
  const firstRunning = Batch.Items.findIndex(item => item.Status === 'running');

  useEffect(() => watchTableContextBatch(Batch.DatabaseId), [Batch.DatabaseId]);

  useEffect(() => {
    const list = listRef.current;
    const row = list?.children[firstRunning];
    if (list && row instanceof HTMLElement) list.scrollTop = row.offsetTop - list.offsetTop - list.clientHeight / 3;
  }, [firstRunning]);

  function close() {
    dismissTableContextBatch(Batch.DatabaseId);
    OnClose();
  }

  return (
    <div className="modal-backdrop status-backdrop" role="presentation" onClick={close}>
      <div
        className="modal-panel table-build-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="table-build-title"
        aria-busy={Batch.Running}
        onClick={event => event.stopPropagation()}
        onKeyDown={event => { if (event.key === 'Escape') close(); }}
      >
        <div className="modal-header">
          <div>
            <h3 id="table-build-title">{Batch.Running ? 'Building Table Contexts' : counts.Failed > 0 ? 'Some tables failed' : 'Table contexts built'}</h3>
            <p className="muted-text" data-i18n-skip="true">{Batch.DatabaseName} · {Batch.ProviderName}</p>
          </div>
          <span className={`badge ${Batch.Running ? 'badge-warning' : counts.Failed > 0 ? 'badge-danger' : 'badge-success'}`}>
            {Batch.Running ? 'Running' : counts.Failed > 0 ? 'Failed' : 'Complete'}
          </span>
        </div>

        <ProgressBar Label="Building Table Contexts" Percent={counts.Percent} Failed={!Batch.Running && counts.Failed > 0} />

        <dl className="crawl-status-facts table-build-facts">
          <div><dt>Tables</dt><dd><bdi dir="ltr">{counts.Finished} / {counts.Total}</bdi></dd></div>
          <div><dt>Failed</dt><dd>{counts.Failed}</dd></div>
          <div><dt>Elapsed</dt><dd>{formatClock(elapsedMs)}</dd></div>
          <div><dt>Time left</dt><dd>{timeLeft}</dd></div>
        </dl>

        <ul className="table-build-list" ref={listRef} tabIndex={0} aria-label="Tables">
          {Batch.Items.map(item => (
            <li key={item.TableId} className={item.Status}>
              <span className="build-step-icon">
                {item.Status === 'done' ? <Icon Name="check" Size={14} /> : item.Status === 'failed' ? <Icon Name="alert" Size={14} /> : item.Status === 'running' ? <span className="setup-spinner" aria-hidden="true" /> : null}
              </span>
              <span className="table-build-name">
                <span data-i18n-skip="true">{item.Name}</span>
                {item.Error && <span className="error-text">{item.Error}</span>}
              </span>
              <span className="muted-text elapsed-time">
                {item.Status === 'waiting' ? 'Waiting' : item.Status === 'running' ? formatClock(now - item.StartedAt) : formatElapsed(item.TotalMs)}
              </span>
            </li>
          ))}
        </ul>

        <div className="modal-actions">
          <span className="muted-text crawl-status-note" style={{ visibility: Batch.Running ? 'visible' : 'hidden' }}>
            You can close this dialog and use other dashboard pages. The build stops if you close or reload this browser tab.
          </span>
          <button type="button" className={Batch.Running ? 'btn-secondary' : 'btn-primary'} onClick={close} autoFocus>{Batch.Running ? 'Run in Background' : 'Close'}</button>
        </div>
      </div>
    </div>
  );
}
