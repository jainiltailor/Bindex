import { useEffect, useState } from 'react'
import { api, type AuditEntry, type Entity, type Grant, type Graph } from '../api/client'
import { formatDateTime, toIsoUtc } from '../lib/format'
import { GraphView } from './GraphView'
import { Timeline } from './Timeline'
import { TypeBadge } from './TypeBadge'

type Props = {
  id: string
  onSelect: (id: string) => void
}

type Loaded =
  | { kind: 'error'; key: string; message: string }
  | { kind: 'ready'; key: string; entity: Entity; graph: Graph; grants: Grant[]; timeline: AuditEntry[] }

type State = { kind: 'loading' } | Loaded

export function EntityView({ id, onSelect }: Props) {
  const [asOfLocal, setAsOfLocal] = useState('')
  const [depth, setDepth] = useState(1)
  const [loaded, setLoaded] = useState<Loaded | null>(null)
  const asOf = toIsoUtc(asOfLocal)
  const requestKey = `${id}|${asOf ?? ''}|${depth}`
  // Until the answer for the current request arrives, show loading rather than the previous entity.
  const state: State = loaded && loaded.key === requestKey ? loaded : { kind: 'loading' }

  useEffect(() => {
    let cancelled = false
    Promise.all([api.entity(id, asOf), api.graph(id, depth, asOf), api.grants(id, asOf), api.timeline(id)])
      .then(([entity, graph, grants, timeline]) => {
        if (!cancelled) setLoaded({ kind: 'ready', key: requestKey, entity, graph, grants, timeline })
      })
      .catch((e: unknown) => {
        if (!cancelled) setLoaded({ kind: 'error', key: requestKey, message: e instanceof Error ? e.message : 'Failed to load' })
      })
    return () => {
      cancelled = true
    }
  }, [id, asOf, depth, requestKey])

  return (
    <section className="entity-view">
      <div className="toolbar">
        <label>
          As of{' '}
          <input type="datetime-local" value={asOfLocal} onChange={(e) => setAsOfLocal(e.target.value)} />
        </label>
        {asOfLocal && (
          <button className="link" onClick={() => setAsOfLocal('')}>
            Back to now
          </button>
        )}
        <label>
          Depth{' '}
          <select value={depth} onChange={(e) => setDepth(Number(e.target.value))}>
            <option value={1}>1 hop</option>
            <option value={2}>2 hops</option>
          </select>
        </label>
      </div>

      {state.kind === 'loading' && <p className="muted">Loading…</p>}
      {state.kind === 'error' && (
        <p className="error">{asOf ? `Not present at that time (${state.message}).` : state.message}</p>
      )}
      {state.kind === 'ready' && (
        <>
          <header className="entity-header card">
            <div>
              <TypeBadge type={state.entity.type} />
              <h2>{state.entity.displayName}</h2>
              <p className="muted mono">{state.entity.key}</p>
            </div>
            <dl className="facts">
              {state.entity.status && (
                <>
                  <dt>Status</dt>
                  <dd>{state.entity.status}</dd>
                </>
              )}
              {Object.entries(state.entity.attributes)
                .filter(([, value]) => value !== null && value !== '')
                .map(([name, value]) => (
                  <span key={name} className="fact">
                    <dt>{name.replace(/_/g, ' ')}</dt>
                    <dd>{value}</dd>
                  </span>
                ))}
              <dt>Version since</dt>
              <dd>{formatDateTime(state.entity.validFrom)}</dd>
            </dl>
          </header>

          <div className="card">
            <h3>Relationships</h3>
            <GraphView graph={state.graph} onSelect={onSelect} />
          </div>

          <div className="columns">
            <div className="card">
              <h3>Access</h3>
              {state.grants.length === 0 ? (
                <p className="muted">No grants.</p>
              ) : (
                <table className="grants">
                  <thead>
                    <tr>
                      <th>Who</th>
                      <th>Can</th>
                      <th>On</th>
                    </tr>
                  </thead>
                  <tbody>
                    {state.grants.map((g) => (
                      <tr key={g.id}>
                        <td>
                          <EntityLink entity={g.principal} focal={id} onSelect={onSelect} />
                        </td>
                        <td>{g.privilege}</td>
                        <td>
                          <EntityLink entity={g.resource} focal={id} onSelect={onSelect} />
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
            </div>
            <div className="card">
              <h3>Timeline</h3>
              <Timeline entries={state.timeline} />
            </div>
          </div>
        </>
      )}
    </section>
  )
}

function EntityLink({ entity, focal, onSelect }: { entity: Entity | null; focal: string; onSelect: (id: string) => void }) {
  if (!entity) return <span className="muted">unknown</span>
  if (entity.id === focal) return <strong>{entity.displayName}</strong>
  return (
    <button className="link" onClick={() => onSelect(entity.id)}>
      {entity.displayName}
    </button>
  )
}
