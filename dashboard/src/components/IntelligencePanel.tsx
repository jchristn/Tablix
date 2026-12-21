import type { ReactNode } from 'react';
import type { DatabaseIntelligenceResponse, RelationshipDetail } from '../types';
import ClipboardButton from './ClipboardButton';
import Icon from './Icon';

const relationshipLimit = 8;
const entityLimit = 8;

export default function IntelligencePanel({ Intelligence }: { Intelligence: DatabaseIntelligenceResponse }) {
  const quality = Intelligence.ContextQuality;
  const domain = Intelligence.Domain;
  const entities = domain?.Entities || [];
  const relationships = Intelligence.Relationships || [];
  const ambiguities = Intelligence.Ambiguities || [];
  const pack = Intelligence.AgentPack;

  return (
    <div className="card intelligence-panel">
      <div className="intelligence-header">
        <div className="intelligence-intro">
          <h3 title="Schema-derived domain intelligence for agents">Database Intelligence</h3>
          {domain?.Summary && <p className="muted-text">{domain.Summary}</p>}
        </div>
        {quality && (
          <div className={`quality-score ${quality.Label === 'Strong' ? 'strong' : quality.Label === 'Good' ? 'good' : 'needs-work'}`} title="Context quality score out of 100">
            <strong>{quality.Score}</strong>
            <span>{quality.Label || 'Quality'}</span>
          </div>
        )}
      </div>

      <div className="intelligence-grid">
        <Section Title="Context Quality" Note={quality ? `${quality.TablesWithContext} of ${quality.TotalTables} table(s) have context` : undefined}>
          {!quality && <Empty>No quality score available.</Empty>}
          {quality && quality.Signals.length === 0 && <Empty>No quality warnings.</Empty>}
          {quality && quality.Signals.length > 0 && (
            <ul>
              {quality.Signals.slice(0, 4).map(signal => (
                <li key={`${signal.Key}-${signal.Message}`}>
                  <span>{signal.Message}</span>
                  {signal.Recommendation && <span className="muted-text">{signal.Recommendation}</span>}
                </li>
              ))}
            </ul>
          )}
        </Section>

        <Section Title="Main Entities" Note={shownOf(entities.length, entityLimit)}>
          {entities.length === 0 && <Empty>No entities identified.</Empty>}
          {entities.length > 0 && (
            <ul>
              {entities.slice(0, entityLimit).map(entity => (
                <li key={entity.TableId || `${entity.SchemaName}.${entity.TableName}`} className="intelligence-row">
                  <code>{entity.SchemaName ? `${entity.SchemaName}.` : ''}<strong>{entity.TableName}</strong></code>
                  {entity.Role && <span className="intelligence-tag">{entity.Role}</span>}
                </li>
              ))}
            </ul>
          )}
        </Section>

        <Section Title="Relationship Intelligence" Note={shownOf(relationships.length, relationshipLimit)}>
          {relationships.length === 0 && <Empty>No relationships found.</Empty>}
          {relationships.length > 0 && (
            <ul>
              {relationships.slice(0, relationshipLimit).map(relationship => (
                <li key={relationshipKey(relationship)} className="intelligence-row">
                  <div className="intelligence-link">
                    <code>{relationship.FromTable}.<strong>{relationship.FromColumn}</strong></code>
                    <Icon Name="arrow" Size={14} />
                    <code>{relationship.ToTable}.<strong>{relationship.ToColumn}</strong></code>
                  </div>
                  <span className={`intelligence-tag${relationship.Source === 'declared_fk' ? ' declared' : ''}`} title={`Confidence ${relationship.Confidence.toFixed(2)}`}>
                    {relationship.Source === 'declared_fk' ? 'Declared' : `Inferred ${Math.round(relationship.Confidence * 100)}%`}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </Section>

        <Section Title="Ambiguity Handling" Note={shownOf(ambiguities.length, 5)}>
          {ambiguities.length === 0 && <Empty>No high-signal ambiguities detected.</Empty>}
          {ambiguities.length > 0 && (
            <ul>
              {ambiguities.slice(0, 5).map(signal => (
                <li key={`${signal.Term}-${signal.Question}`}>
                  <span>{signal.Question}</span>
                  {signal.Candidates.length > 0 && (
                    <span className="intelligence-candidates">
                      {signal.Candidates.slice(0, 4).map(candidate => <code key={candidate}>{candidate}</code>)}
                    </span>
                  )}
                </li>
              ))}
            </ul>
          )}
        </Section>
      </div>

      {pack && (
        <section className="agent-pack-panel">
          <div className="intelligence-section-header">
            <h4>Agent Pack</h4>
            <ClipboardButton text={pack.Markdown || ''} title="Copy agent pack" label="Copy agent pack" />
          </div>
          {pack.SuggestedQuestions.length > 0 && (
            <div className="agent-pack-questions">
              {pack.SuggestedQuestions.slice(0, 6).map(question => <span key={question}>{question}</span>)}
            </div>
          )}
          <pre>{pack.Markdown}</pre>
        </section>
      )}
    </div>
  );
}

function Section({ Title, Note, children }: { Title: string; Note?: string; children: ReactNode }) {
  return (
    <section className="intelligence-section">
      <div className="intelligence-section-header">
        <h4>{Title}</h4>
        {Note && <span className="muted-text">{Note}</span>}
      </div>
      {children}
    </section>
  );
}

function Empty({ children }: { children: ReactNode }) {
  return <p className="muted-text">{children}</p>;
}

function shownOf(total: number, limit: number) {
  if (total === 0) return undefined;
  return total > limit ? `${limit} of ${total}` : String(total);
}

function relationshipKey(relationship: RelationshipDetail) {
  return [relationship.FromSchema, relationship.FromTable, relationship.FromColumn, relationship.ToSchema, relationship.ToTable, relationship.ToColumn, relationship.Source].join('|');
}
