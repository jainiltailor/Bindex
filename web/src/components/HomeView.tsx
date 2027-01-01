import { useEffect, useState } from 'react'
import { api, entityTypes, type AuditEntry, type ChainVerification, type DemoSyncResult, type Overview } from '../api/client'
import { formatDateTime } from '../lib/format'
import { Timeline } from './Timeline'

type Props = { onDataChanged: () => void; onNavigate: (view: 'findings' | 'review' | 'sources' | 'reports') => void }

export function HomeView({ onDataChanged, onNavigate }: Props) {
  const [chain, setChain] = useState<ChainVerification | null>(null)
  const [recent, setRecent] = useState<AuditEntry[]>([])
  const [overview, setOverview] = useState<Overview | null>(null)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [version, setVersion] = useState(0)

  useEffect(() => {
    api.verify().then(setChain).catch(() => setChain(null))
    api.audit(20).then(setRecent).catch(() => setRecent([]))
    api.overview().then(setOverview).catch(() => setOverview(null))
  }, [version])

  async function loadDemo(day: 1 | 2) {
    setBusy(true)
    setMessage(null)
    try {
      const result = await api.loadDemo(day)
      setMessage(summarise(day, result))
      setVersion((v) => v + 1)
      onDataChanged()
    } catch (e) {
      setMessage(e instanceof Error ? `Could not load the demo: ${e.message}` : 'Could not load the demo.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="home">
      <div className="card">
        <h2>See who has what, on which device, and why.</h2>
        <p>
          Search for a person, device, application or group on the left to see its relationships, its access and
          everything that changed.
        </p>
        <div className="actions">
          <button disabled={busy} onClick={() => loadDemo(1)}>
            Load demo: day 1
          </button>
          <button disabled={busy} onClick={() => loadDemo(2)}>
            Apply day 2 changes
          </button>
        </div>
        {message && <p className="notice" role="status">{message}</p>}
      </div>

      {overview && <OverviewCards overview={overview} onNavigate={onNavigate} />}

      <div className="card">
        <h3>
          Audit log{' '}
          {chain && (
            <span className={chain.isValid ? 'badge ok' : 'badge bad'}>
              {chain.isValid ? `chain intact · ${chain.eventsChecked} events` : `tampering at event ${chain.firstBrokenEventId}`}
            </span>
          )}
        </h3>
        {chain?.head && (
          <p className="chain-head">
            Chain head: event {chain.head.eventId} · <code title={chain.head.hash}>{chain.head.hash.slice(0, 16)}…</code>{' '}
            <span className="muted">Record this outside Bindex; checking against it later proves no events were removed.</span>
          </p>
        )}
        <p className="export-links">
          Export: <a href="/api/audit/export?format=csv">CSV</a> · <a href="/api/audit/export?format=ndjson">NDJSON</a> ·{' '}
          <a href="/api/audit/report" target="_blank" rel="noreferrer">
            verification report
          </a>
        </p>
        <Timeline entries={recent} />
      </div>
    </section>
  )
}

function summarise(day: 1 | 2, result: DemoSyncResult): string {
  const r = result.report
  if (r.auditEvents === 0) return `Day ${day}: nothing changed.`
  return (
    `Day ${day}: ${r.entitiesAdded} added, ${r.entitiesChanged} changed, ${r.entitiesRemoved} removed; ` +
    `${r.edgesAdded + r.grantsAdded} links opened, ${r.edgesRemoved + r.grantsRemoved} closed; ` +
    `${result.conflicts} identity conflicts, ${result.review} items for review.`
  )
}

function OverviewCards({ overview, onNavigate }: { overview: Overview; onNavigate: Props['onNavigate'] }) {
  const total = entityTypes.reduce((n, t) => n + overview.entities[t], 0)
  const relationships = Object.values(overview.relationships).reduce((n, c) => n + c, 0)
  const findings = overview.openFindings.high + overview.openFindings.medium + overview.openFindings.low

  if (total === 0) {
    return (
      <div className="card">
        <h3>No data yet</h3>
        <p className="muted">
          Load the demo above to explore a sample estate, or{' '}
          <button className="link" onClick={() => onNavigate('sources')}>
            add your first source
          </button>
          .
        </p>
      </div>
    )
  }

  return (
    <>
      <div className="tiles">
        {entityTypes.map((t) => (
          <div key={t} className="tile">
            <span className="tile-value">{overview.entities[t].toLocaleString()}</span>
            <span className="tile-label">{t === 'Resource' ? 'Sites and resources' : `${t}s`}</span>
          </div>
        ))}
        <div className="tile">
          <span className="tile-value">{relationships.toLocaleString()}</span>
          <span className="tile-label">Relationships</span>
        </div>
        <div className="tile">
          <span className="tile-value">{overview.grants.toLocaleString()}</span>
          <span className="tile-label">Grants</span>
        </div>
      </div>

      <div className="columns">
        <div className="card">
          <h3>Needs attention</h3>
          <ul className="attention">
            <li>
              <button className="link" onClick={() => onNavigate('findings')}>
                {findings.toLocaleString()} open finding(s)
              </button>
              {overview.openFindings.high > 0 && <span className="severity high">{overview.openFindings.high} high</span>}
            </li>
            <li>
              <button className="link" onClick={() => onNavigate('review')}>
                {overview.openReview.toLocaleString()} item(s) to review
              </button>
            </li>
            <li>
              <button className="link" onClick={() => onNavigate('reports')}>
                Reports: effective access, devices, models
              </button>
            </li>
          </ul>
        </div>
        <div className="card">
          <h3>Sources</h3>
          {overview.sources.length === 0 ? (
            <p className="muted">
              No registered sources yet{overview.lastChangeAt ? ' (the data shown came from the demo loader)' : ''}.{' '}
              <button className="link" onClick={() => onNavigate('sources')}>
                Add one
              </button>
            </p>
          ) : (
            <ul className="attention">
              {overview.sources.map((s) => (
                <li key={s.name}>
                  <strong>{s.name}</strong> <span className="muted">({s.kind})</span> ·{' '}
                  {s.paused ? 'paused' : !s.enabled ? 'disabled' : s.lastSyncAt ? `synced ${formatDateTime(s.lastSyncAt)}` : 'never synced'}
                  {s.lastStatus === 'failed' && <span className="severity high">failed</span>}
                </li>
              ))}
            </ul>
          )}
          {overview.lastChangeAt && <p className="muted">Last change recorded {formatDateTime(overview.lastChangeAt)}.</p>}
        </div>
      </div>
    </>
  )
}
