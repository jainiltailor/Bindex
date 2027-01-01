import { useEffect, useState } from 'react'
import { api, type PolicyFinding, type PolicySummary } from '../api/client'
import { formatDateTime, humanise } from '../lib/format'

const ruleHelp: Record<string, string> = {
  'leaver-holds-access': 'People marked as leavers who still hold grants or group memberships.',
  'leaver-still-active': 'People marked as leavers whose activity, such as sign-ins, continues after their leave date.',
  'unapproved-model': 'Devices running a model that is not on the approved list.',
  'unassigned-device': 'Active devices nobody is assigned to.',
}

export function FindingsView({ onSelect }: { onSelect: (id: string) => void }) {
  const [status, setStatus] = useState<'open' | 'resolved'>('open')
  const [rule, setRule] = useState('')
  const [findings, setFindings] = useState<PolicyFinding[]>([])
  const [summary, setSummary] = useState<PolicySummary[]>([])
  const [version, setVersion] = useState(0)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    api
      .findings(status, rule || undefined)
      .then(setFindings)
      .catch((e: unknown) => setError(e instanceof Error ? e.message : 'Failed to load'))
    api.policySummary().then(setSummary).catch(() => setSummary([]))
  }, [status, rule, version])

  const rules = [...new Set(summary.map((s) => s.ruleId))].sort()
  const count = (r: string) => summary.filter((s) => s.ruleId === r).reduce((n, s) => n + s.count, 0)

  async function evaluate() {
    setError(null)
    try {
      const run = await api.evaluatePolicies()
      setMessage(`${run.newFindings} new, ${run.stillOpen} still open, ${run.resolved} resolved.`)
      setVersion((v) => v + 1)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Evaluation failed')
    }
  }

  return (
    <section>
      <div className="card">
        <div className="card-head">
          <h2>Findings</h2>
          <div className="type-filter">
            {(['open', 'resolved'] as const).map((s) => (
              <button key={s} className={status === s ? 'chip active' : 'chip'} onClick={() => setStatus(s)}>
                {humanise(s)}
              </button>
            ))}
            <button onClick={evaluate}>Evaluate now</button>
            <a className="button" href={api.reportCsvUrl('findings')} title="All open findings as CSV, highest severity first">
              Download CSV
            </a>
          </div>
        </div>
        <p className="muted">Policy rules run after every sync. A finding resolves itself once a later sync no longer matches it.</p>
        {message && <p>{message}</p>}
        {error && <p className="error" role="alert">{error}</p>}
        <div className="type-filter">
          <button className={rule === '' ? 'chip active' : 'chip'} onClick={() => setRule('')}>
            All rules
          </button>
          {rules.map((r) => (
            <button key={r} className={rule === r ? 'chip active' : 'chip'} onClick={() => setRule(r)} title={ruleHelp[r]}>
              {humanise(r)} ({count(r)})
            </button>
          ))}
        </div>
        {rule && ruleHelp[rule] && <p className="muted">{ruleHelp[rule]}</p>}
      </div>

      <div className="card">
        {findings.length === 0 ? (
          <p className="muted">No {status} findings.</p>
        ) : (
          <table className="grants">
            <thead>
              <tr>
                <th scope="col">Severity</th>
                <th scope="col">Finding</th>
                <th scope="col">Subject</th>
                <th scope="col">{status === 'open' ? 'First seen' : 'Resolved'}</th>
              </tr>
            </thead>
            <tbody>
              {findings.map((f) => (
                <tr key={f.id}>
                  <td>
                    <span className={`severity ${f.severity}`}>{f.severity}</span>
                  </td>
                  <td>{f.message}</td>
                  <td>
                    {f.subject ? (
                      <button className="link" onClick={() => onSelect(f.subject!.id)}>
                        {f.subject.displayName}
                      </button>
                    ) : (
                      <span className="muted">removed</span>
                    )}
                  </td>
                  <td>{formatDateTime(status === 'open' ? f.firstSeenAt : (f.resolvedAt ?? f.lastSeenAt))}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </section>
  )
}
