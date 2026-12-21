import { useEffect, useRef } from 'react';
import type { ContextBuild, ContextBuildStage } from '../utils/contextBuilds';
import { formatElapsed } from '../utils/format';
import ElapsedTime from './ElapsedTime';
import Icon from './Icon';
import ProgressBar from './ProgressBar';

const stages: { Stage: ContextBuildStage; Label: string }[] = [
  { Stage: 'prepared', Label: 'Prepare the schema' },
  { Stage: 'reading', Label: 'Model reads the schema' },
  { Stage: 'thinking', Label: 'Model thinks' },
  { Stage: 'writing', Label: 'Model writes the context' },
  { Stage: 'saving', Label: 'Save the context' },
];

/** The steps of a running build with their times, and the text as the model writes it. */
export default function ContextBuildProgress({ Build }: { Build: ContextBuild }) {
  const textRef = useRef<HTMLPreElement | null>(null);
  // Not every model reports its thinking, so that step appears only when it happens.
  const visible = stages.filter(item => item.Stage !== 'thinking' || Build.StageStartedAt.thinking);
  const current = visible.findIndex(item => item.Stage === Build.Stage);
  const tables = Build.TableCount == null ? '-' : Build.TablesIncluded === Build.TableCount ? String(Build.TableCount) : `${Build.TablesIncluded} / ${Build.TableCount}`;

  useEffect(() => {
    if (textRef.current) textRef.current.scrollTop = textRef.current.scrollHeight;
  }, [Build.Context]);

  function stepTime(index: number) {
    const startedAt = Build.StageStartedAt[visible[index].Stage];
    if (startedAt == null) return null;
    if (index === current) return <ElapsedTime StartedAt={startedAt} />;
    const next = visible.slice(index + 1).map(item => Build.StageStartedAt[item.Stage]).find(value => value != null);
    return next == null ? null : formatElapsed(next - startedAt);
  }

  return (
    <div className="context-build-live">
      <ProgressBar Label="Building Context" />

      <div className="context-build-columns">
        <ol className="build-steps">
          {visible.map((item, index) => (
            <li key={item.Stage} className={index < current ? 'done' : index === current ? 'current' : ''} aria-current={index === current ? 'step' : undefined}>
              <span className="build-step-icon">{index < current ? <Icon Name="check" Size={14} /> : index === current ? <span className="setup-spinner" aria-hidden="true" /> : null}</span>
              <span>{item.Label}</span>
              <span className="muted-text elapsed-time">{stepTime(index)}</span>
            </li>
          ))}
        </ol>

        <dl className="status-modal-facts">
          <div><dt>Provider</dt><dd data-i18n-skip="true">{Build.ProviderName}</dd></div>
          <div><dt>Elapsed</dt><dd><ElapsedTime StartedAt={Build.StartedAt} /></dd></div>
          <div><dt>Tables</dt><dd><bdi dir="ltr">{tables}</bdi></dd></div>
          <div><dt>Input tokens</dt><dd>{Build.PromptTokens == null ? '-' : `~${Build.PromptTokens.toLocaleString()}`}</dd></div>
          <div><dt>Characters written</dt><dd className="elapsed-time">{Build.OutputCharacters.toLocaleString()}</dd></div>
        </dl>
      </div>

      {Build.Context
        ? <pre className="context-build-text" ref={textRef} tabIndex={0} dir="auto">{Build.Context}</pre>
        : <p className="context-build-text muted-text">The text appears here as the model writes it.</p>}
    </div>
  );
}
