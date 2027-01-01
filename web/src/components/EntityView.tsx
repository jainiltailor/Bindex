import { useEffect, useState } from 'react'
import { api, type AccessHolder, type AuditEntry, type EffectiveAccess, type Entity, type Grant, type Graph } from '../api/client'
import { formatDateTime, toIsoUtc } from '../lib/format'
import { GraphView } from './GraphView'
import { Provenance } from './Provenance'
import { ActivityCard } from './ActivityCard'
import { Timeline } from './Timeline'
import { TypeBadge } from './TypeBadge'

type Props = {
  id: string
  onSelect: (id: string) => void
}

type Loaded =
  | { kind: 'error'; key: string; message: string }
  | {
      kind: 'ready'
      key: string
      entity: Entity
      graph: Graph
      grants: Grant[]
      access: EffectiveAccess
      holders: AccessHolder[]
      timeline: AuditEntry[]
    }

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
    Promise.all([
      api.entity(id, asOf),
      api.graph(id, depth, asOf),
      api.grants(id, asOf),
      api.access(id, asOf),
      api.holders(id, asOf),
      api.timeline(id),
    ])
      .then(([entity, graph, grants, access, holders, timeline]) => {
        if (!cancelled) setLoaded({ kind: 'ready', key: requestKey, entity, graph, grants, access, holders, timeline })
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
        <p className="error" role="alert">{asOf ? `Not present at that time (${state.message}).` : state.message}</p>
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

          <div className="card">
            <Provenance entity={state.entity} graph={state.graph} grants={state.grants} />
          </div>

          <div className="card">
            <h3>Recent activity</h3>
            <ActivityCard entityId={id} onSelect={onSelect} />
          </div>

          <div className="columns">
            <div className="card">
              <AccessCard state={state} focal={id} onSelect={onSelect} />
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

type Ready = Extract<Loaded, { kind: 'ready' }>

function AccessCard({ state, focal, onSelect }: { state: Ready; focal: string; onSelect: (id: string) => void }) {
  const type = state.entity.type
  if (type === 'User' || type === 'Group') {
    const { access } = state
    return (
      <>
        <h3>Effective access</h3>
        {access.groups.length > 0 && (
          <p className="muted small">
            Member of {access.groups.length} group{access.groups.length === 1 ? '' : 's'}, including nested ones
            {access.truncated && ' (nesting is deeper than shown)'}.
          </p>
        )}
        {access.grants.length === 0 ? (
          <p className="muted">No access.</p>
        ) : (
          <table className="grants">
            <thead>
              <tr>
                <th scope="col">Can</th>
                <th scope="col">On</th>
                <th scope="col">Through</th>
              </tr>
            </thead>
            <tbody>
              {access.grants.map((g) => (
                <tr key={g.grant.id}>
                  <td>{g.grant.privilege}</td>
                  <td>
                    <EntityLink entity={g.grant.resource} focal={focal} onSelect={onSelect} />
                    {g.wildcard && <span className="muted small"> (covers all)</span>}
                  </td>
                  <td>
                    <Path via={g.via} focal={focal} onSelect={onSelect} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </>
    )
  }

  if (type === 'Resource' || type === 'Device') {
    return (
      <>
        <h3>Who can reach it</h3>
        {state.holders.length === 0 ? (
          <p className="muted">Nobody has access.</p>
        ) : (
          <table className="grants">
            <thead>
              <tr>
                <th scope="col">Who</th>
                <th scope="col">Can</th>
                <th scope="col">Through</th>
              </tr>
            </thead>
            <tbody>
              {state.holders.map((h) => (
                <tr key={`${h.entity.id}|${h.grant.id}`}>
                  <td>
                    <EntityLink entity={h.entity} focal={focal} onSelect={onSelect} />
                  </td>
                  <td>
                    {h.grant.privilege}
                    {h.wildcard && <span className="muted small"> (on {h.grant.resource?.displayName})</span>}
                  </td>
                  <td>
                    <Path via={h.via} focal={focal} onSelect={onSelect} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </>
    )
  }

  return (
    <>
      <h3>Access</h3>
      {state.grants.length === 0 ? (
        <p className="muted">No grants.</p>
      ) : (
        <table className="grants">
          <thead>
            <tr>
              <th scope="col">Who</th>
              <th scope="col">Can</th>
              <th scope="col">On</th>
            </tr>
          </thead>
          <tbody>
            {state.grants.map((g) => (
              <tr key={g.id}>
                <td>
                  <EntityLink entity={g.principal} focal={focal} onSelect={onSelect} />
                </td>
                <td>{g.privilege}</td>
                <td>
                  <EntityLink entity={g.resource} focal={focal} onSelect={onSelect} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  )
}

function Path({ via, focal, onSelect }: { via: Entity[]; focal: string; onSelect: (id: string) => void }) {
  if (via.length === 0) return <span className="muted">directly</span>
  return (
    <span className="path">
      {via.map((group, i) => (
        <span key={group.id}>
          {i > 0 && <span className="muted"> › </span>}
          <EntityLink entity={group} focal={focal} onSelect={onSelect} />
        </span>
      ))}
    </span>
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
