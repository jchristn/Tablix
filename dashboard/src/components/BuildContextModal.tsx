import { useEffect, useState } from 'react';
import { dismissContextBuild, startContextBuild, useContextBuild, watchContextBuild } from '../utils/contextBuilds';
import { formatElapsed } from '../utils/format';
import type { ModelProviderSummary } from '../types';
import ElapsedTime from './ElapsedTime';
import Icon from './Icon';
import ProgressBar from './ProgressBar';

interface BuildContextModalProps {
  DatabaseId: string;
  DatabaseName: string;
  DefaultPrompt: string;
  DefaultProviderId: string;
  Providers: ModelProviderSummary[];
  OnClose: () => void;
}

/** Starts a database context build and shows it. The build keeps running when the dialog is closed. */
export default function BuildContextModal({ DatabaseId, DatabaseName, DefaultPrompt, DefaultProviderId, Providers, OnClose }: BuildContextModalProps) {
  const build = useContextBuild(DatabaseId);
  const [prompt, setPrompt] = useState(build?.Prompt || DefaultPrompt);
  const [providerId, setProviderId] = useState(build?.ProviderId || DefaultProviderId || Providers[0]?.Id || '');
  const running = build?.Status === 'running';
  const succeeded = build?.Status === 'success';

  useEffect(() => watchContextBuild(DatabaseId), [DatabaseId]);

  function close() {
    dismissContextBuild(DatabaseId);
    OnClose();
  }

  function submit(event: React.FormEvent) {
    event.preventDefault();
    const provider = Providers.find(item => item.Id === providerId);
    startContextBuild({
      DatabaseId,
      DatabaseName,
      ProviderId: providerId,
      ProviderName: provider ? providerLabel(provider) : providerId,
      Prompt: prompt,
    });
  }

  return (
    <div className="modal-backdrop" role="presentation" onClick={close}>
      <div
        className="modal-panel context-build-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="build-context-title"
        aria-busy={running}
        onClick={event => event.stopPropagation()}
        onKeyDown={event => { if (event.key === 'Escape') close(); }}
      >
        <div className="modal-header">
          <div>
            <h3 id="build-context-title">{running ? 'Building Context' : succeeded ? 'Context built' : 'Build Context'}</h3>
            <p className="muted-text" data-i18n-skip="true">{DatabaseName}</p>
          </div>
          <button type="button" className="icon-action" aria-label="Close build context dialog" title="Close" onClick={close}>
            <Icon Name="close" />
          </button>
        </div>

        {build && running && (
          <div className="context-build-progress">
            <ProgressBar Label="Building Context" />
            <p role="status">The model is reading the schema and writing the context. This can take a few minutes for a large database.</p>
            <dl className="status-modal-facts">
              <div><dt>Provider</dt><dd data-i18n-skip="true">{build.ProviderName}</dd></div>
              <div><dt>Elapsed</dt><dd><ElapsedTime StartedAt={build.StartedAt} /></dd></div>
            </dl>
            <p className="context-build-note">
              <Icon Name="check" />
              <span>You can close this dialog or leave the page. The build continues on the server, and the context is saved when it finishes.</span>
            </p>
            <div className="modal-actions">
              <button type="button" className="btn-secondary" onClick={close} autoFocus>Run in Background</button>
            </div>
          </div>
        )}

        {build && succeeded && (
          <div className="context-build-progress">
            <p role="status">The new context is saved.</p>
            <dl className="status-modal-facts">
              <div><dt>Provider</dt><dd data-i18n-skip="true">{build.ProviderName}</dd></div>
              <div><dt>Elapsed</dt><dd>{formatElapsed(build.TotalMs)}</dd></div>
            </dl>
            <div className="context-result">
              <strong>Saved context</strong>
              <pre>{build.Context}</pre>
            </div>
            <div className="modal-actions">
              <button type="button" className="btn-primary" onClick={close} autoFocus>Close</button>
            </div>
          </div>
        )}

        {!running && !succeeded && (
          <form onSubmit={submit} className="context-build-form">
            <div className="form-group">
              <label title="Select which configured model provider should generate context">Provider</label>
              <select value={providerId} onChange={event => setProviderId(event.target.value)} disabled={Providers.length === 0}>
                {Providers.map(provider => <option key={provider.Id} value={provider.Id}>{providerLabel(provider)}</option>)}
              </select>
            </div>

            <div className="form-group">
              <label title="Instructions sent to the model along with the last crawled schema">Prompt</label>
              <textarea value={prompt} onChange={event => setPrompt(event.target.value)} rows={10} />
            </div>

            {build?.Error && <p className="error-text" role="alert">{build.Error}</p>}

            <div className="modal-actions">
              <button type="button" className="btn-secondary" onClick={close}>Close</button>
              <button type="submit" className="btn-primary" disabled={!prompt.trim() || !providerId}>Build and Save</button>
            </div>
          </form>
        )}
      </div>
    </div>
  );
}

function providerLabel(provider: ModelProviderSummary) {
  return `${provider.Name || provider.Id} - ${provider.Model || provider.Type}`;
}
