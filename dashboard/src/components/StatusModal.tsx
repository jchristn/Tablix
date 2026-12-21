import type { ReactNode } from 'react';
import Icon from './Icon';

export type StatusTone = 'busy' | 'success' | 'error';

interface StatusModalProps {
  Open: boolean;
  Tone: StatusTone;
  Title: string;
  Subtitle?: string | null;
  Message?: string | null;
  Facts?: { Label: string; Value: string }[];
  OnClose: () => void;
  children?: ReactNode;
}

/** Reports the progress and outcome of an action the user started, in place of text elsewhere on the page. */
export default function StatusModal({ Open, Tone, Title, Subtitle, Message, Facts = [], OnClose, children }: StatusModalProps) {
  if (!Open) return null;

  return (
    <div className="modal-backdrop status-backdrop" role="presentation" onClick={OnClose}>
      <div
        className={`modal-panel status-modal${children ? ' wide' : ''}`}
        role={Tone === 'error' ? 'alertdialog' : 'dialog'}
        aria-modal="true"
        aria-labelledby="status-modal-title"
        aria-busy={Tone === 'busy'}
        onClick={event => event.stopPropagation()}
        onKeyDown={event => { if (event.key === 'Escape') OnClose(); }}
      >
        <div className="status-modal-body">
          <span className={`status-modal-icon ${Tone}`}>
            {Tone === 'busy' ? <span className="setup-spinner" aria-hidden="true" /> : <Icon Name={Tone === 'success' ? 'check' : 'alert'} Size={22} />}
          </span>
          <div className="status-modal-text">
            <h3 id="status-modal-title">{Title}</h3>
            {Subtitle && <p className="muted-text">{Subtitle}</p>}
            {Message && <p className={Tone === 'error' ? 'status-modal-message error' : 'status-modal-message'}>{Message}</p>}
            {Facts.length > 0 && (
              <dl className="status-modal-facts">
                {Facts.map(fact => <div key={fact.Label}><dt>{fact.Label}</dt><dd>{fact.Value}</dd></div>)}
              </dl>
            )}
          </div>
        </div>
        {children}
        <div className="modal-actions">
          <button type="button" className="btn-secondary" onClick={OnClose} autoFocus>Close</button>
        </div>
      </div>
    </div>
  );
}
