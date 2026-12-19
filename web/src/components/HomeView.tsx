import { useEffect, useState } from 'react'
import { api, type AuditEntry, type ChainVerification, type DemoSyncResult } from '../api/client'
import { Timeline } from './Timeline'

type Props = { onDataChanged: () => void }

export function HomeView({ onDataChanged }: Props) {
  const [chain, setChain] = useState<ChainVerification | null>(null)
  const [recent, setRecent] = useState<AuditEntry[]>([])
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [version, setVersion] = useState(0)

  useEffect(() => {
    api.verify().then(setChain).catch(() => setChain(null))
    api.audit(20).then(setRecent).catch(() => setRecent([]))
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
        {message && <p className="notice">{message}</p>}
      </div>

      <div className="card">
        <h3>
          Audit log{' '}
          {chain && (
            <span className={chain.isValid ? 'badge ok' : 'badge bad'}>
              {chain.isValid ? `chain intact · ${chain.eventsChecked} events` : `tampering at event ${chain.firstBrokenEventId}`}
            </span>
          )}
        </h3>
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
