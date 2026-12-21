import { Link } from 'react-router-dom';
import { dismissContextBuild, useContextBuilds } from '../utils/contextBuilds';
import ElapsedTime from './ElapsedTime';
import Icon from './Icon';
import ProgressBar from './ProgressBar';

/** Follows context builds whose dialog is closed, on every page. */
export default function ContextBuildNotices() {
  const { Builds, WatchedDatabaseId } = useContextBuilds();
  const visible = Builds.filter(build => build.DatabaseId !== WatchedDatabaseId);

  return (
    <div className="build-notices" aria-live="polite">
      {visible.map(build => (
        <div key={build.DatabaseId} className={`build-notice ${build.Status}`}>
          <div className="build-notice-header">
            {build.Status !== 'running' && <Icon Name={build.Status === 'success' ? 'check' : 'alert'} />}
            <strong>{build.Status === 'running' ? 'Building Context' : build.Status === 'success' ? 'Context built' : 'Context build failed'}</strong>
            {build.Status === 'running'
              ? <span className="muted-text" aria-hidden="true"><ElapsedTime StartedAt={build.StartedAt} /></span>
              : <button type="button" className="icon-action" aria-label="Dismiss" onClick={() => dismissContextBuild(build.DatabaseId)}><Icon Name="close" Size={16} /></button>}
          </div>
          <Link to={`/databases/${build.DatabaseId}`} data-i18n-skip="true">{build.DatabaseName}</Link>
          {build.Status === 'running' && <ProgressBar Label="Building Context" />}
          {build.Error && <p className="error-text">{build.Error}</p>}
        </div>
      ))}
    </div>
  );
}
