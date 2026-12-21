import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { dismissContextBuild, useContextBuilds } from '../utils/contextBuilds';
import { countItems, dismissTableContextBatch, useTableContextBatches } from '../utils/tableContextBuilds';
import ElapsedTime from './ElapsedTime';
import Icon from './Icon';
import ProgressBar from './ProgressBar';

/** Follows context builds whose dialog is closed, on every page. */
export default function ContextBuildNotices() {
  const contextBuilds = useContextBuilds();
  const tableBatches = useTableContextBatches();

  return (
    <div className="build-notices" aria-live="polite">
      {contextBuilds.Builds.filter(build => build.DatabaseId !== contextBuilds.WatchedDatabaseId).map(build => (
        <Notice
          key={`database-${build.DatabaseId}`}
          Status={build.Status}
          Title={build.Status === 'running' ? 'Building Context' : build.Status === 'success' ? 'Context built' : 'Context build failed'}
          StartedAt={build.StartedAt}
          Href={`/databases/${build.DatabaseId}`}
          Name={build.DatabaseName}
          OnDismiss={() => dismissContextBuild(build.DatabaseId)}
        >
          {build.Status === 'running' && <ProgressBar Label="Building Context" />}
          {build.Error && <p className="error-text">{build.Error}</p>}
        </Notice>
      ))}
      {tableBatches.Batches.filter(batch => batch.DatabaseId !== tableBatches.WatchedDatabaseId).map(batch => {
        const counts = countItems(batch);
        return (
          <Notice
            key={`tables-${batch.DatabaseId}`}
            Status={batch.Running ? 'running' : counts.Failed > 0 ? 'error' : 'success'}
            Title={batch.Running ? 'Building Table Contexts' : counts.Failed > 0 ? 'Some tables failed' : 'Table contexts built'}
            StartedAt={batch.StartedAt}
            Href="/tables"
            Name={`${batch.DatabaseName} · ${counts.Done} / ${counts.Total}`}
            OnDismiss={() => dismissTableContextBatch(batch.DatabaseId)}
          >
            {batch.Running && <ProgressBar Label="Building Table Contexts" Percent={counts.Percent} />}
          </Notice>
        );
      })}
    </div>
  );
}

interface NoticeProps {
  Status: 'running' | 'success' | 'error';
  Title: string;
  StartedAt: number;
  Href: string;
  Name: string;
  OnDismiss: () => void;
  children?: ReactNode;
}

function Notice({ Status, Title, StartedAt, Href, Name, OnDismiss, children }: NoticeProps) {
  return (
    <div className={`build-notice ${Status}`}>
      <div className="build-notice-header">
        {Status !== 'running' && <Icon Name={Status === 'success' ? 'check' : 'alert'} />}
        <strong>{Title}</strong>
        {Status === 'running'
          ? <span className="muted-text" aria-hidden="true"><ElapsedTime StartedAt={StartedAt} /></span>
          : <button type="button" className="icon-action" aria-label="Dismiss" onClick={OnDismiss}><Icon Name="close" Size={16} /></button>}
      </div>
      <Link to={Href} data-i18n-skip="true">{Name}</Link>
      {children}
    </div>
  );
}
