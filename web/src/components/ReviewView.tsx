import { useEffect, useState } from 'react'
import { api, type LinkDiscovery, type ReviewItem, type ReviewSummary } from '../api/client'
import { formatDateTime, humanise } from '../lib/format'

const kindHelp: Record<string, string> = {
  'match-conflict': 'Two entities claim the same identifier, so it cannot be used to find either of them.',
  'ambiguous-endpoint': 'A link points at an identifier that several entities share. It was not created.',
  'unresolved-endpoint': 'A link points at something no source describes. It was not created.',
  'mapping-issue': 'A row the mapping could not use, for example because its key was empty.',
}

export function ReviewView() {
  const [status, setStatus] = useState<'open' | 'dismissed' | 'resolved'>('open')
  const [kind, setKind] = useState<string>('')
  const [items, setItems] = useState<ReviewItem[]>([])
  const [summary, setSummary] = useState<ReviewSummary[]>([])
  const [version, setVersion] = useState(0)
  const [links, setLinks] = useState<LinkDiscovery | null>(null)
  const [scanning, setScanning] = useState(false)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    api.review(status, kind || undefined).then(setItems).catch((e: unknown) => setError(e instanceof Error ? e.message : 'Failed to load'))
    api.reviewSummary().then(setSummary).catch(() => setSummary([]))
  }, [status, kind, version])

  const kinds = [...new Set(summary.map((s) => s.kind))].sort()
  const count = (k: string) => summary.filter((s) => s.kind === k && s.status === status).reduce((n, s) => n + s.count, 0)

  async function act(item: ReviewItem) {
    await (item.status === 'dismissed' ? api.reopen(item.id) : api.dismiss(item.id))
    setVersion((v) => v + 1)
  }

  async function scan() {
    setScanning(true)
    setError(null)
    try {
      setLinks(await api.discoverLinks())
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Discovery failed')
    } finally {
      setScanning(false)
    }
  }

  return (
    <section>
      <div className="card">
        <div className="card-head">
          <h2>Review</h2>
          <div className="type-filter">
            {(['open', 'dismissed', 'resolved'] as const).map((s) => (
              <button key={s} className={status === s ? 'chip active' : 'chip'} onClick={() => setStatus(s)}>
                {humanise(s)}
              </button>
            ))}
          </div>
        </div>
        <p className="muted">
          Bindex never guesses. Anything it could not decide with certainty waits here. Items close themselves when a later sync
          no longer sees the problem.
        </p>
        <div className="type-filter">
          <button className={kind === '' ? 'chip active' : 'chip'} onClick={() => setKind('')}>
            All
          </button>
          {kinds.map((k) => (
            <button key={k} className={kind === k ? 'chip active' : 'chip'} onClick={() => setKind(k)}>
              {humanise(k)} · {count(k)}
            </button>
          ))}
        </div>
        {error && <p className="error" role="alert">{error}</p>}
        {kind && kindHelp[kind] && <p className="notice">{kindHelp[kind]}</p>}
        <ul className="review-list">
          {items.map((item) => (
            <li key={item.id}>
              <div>
                <span className="badge">{humanise(item.kind)}</span> {item.description}
                <div className="muted small">
                  {item.source && `${item.source} · ${item.sourceObject ?? ''} row ${item.rowKey ?? ''} · `}
                  first seen {formatDateTime(item.firstSeen)}
                </div>
              </div>
              {item.status !== 'resolved' && (
                <button className="link" onClick={() => void act(item)}>
                  {item.status === 'dismissed' ? 'Reopen' : 'Dismiss'}
                </button>
              )}
            </li>
          ))}
          {items.length === 0 && <li className="muted">Nothing here.</li>}
        </ul>
      </div>

      <div className="card">
        <div className="card-head">
          <h3>Hidden links</h3>
          <div className="actions inline">
            <button disabled={scanning} onClick={() => void scan()}>
              {scanning ? 'Scanning…' : 'Find hidden links'}
            </button>
          </div>
        </div>
        <p className="muted">
          Compares the values in every column across your sources. When most values of one column appear in a unique column
          elsewhere, it is probably a reference that no binding table declares. Confirm it by adding a relationship to a mapping.
        </p>
        {links && (
          <>
            <p className="muted small">
              Scanned {links.columnsScanned} columns in {links.sourcesScanned.join(', ') || 'no sources'}.
              {Object.entries(links.failures).map(([s, m]) => ` ${s} failed: ${m}.`)}
            </p>
            <table className="sources">
              <thead>
                <tr>
                  <th scope="col">Column</th>
                  <th scope="col">Probably refers to</th>
                  <th scope="col">Overlap</th>
                  <th scope="col">Not found</th>
                </tr>
              </thead>
              <tbody>
                {links.suggestions.map((s) => (
                  <tr key={`${s.dependent}>${s.referenced}`} title={s.explanation}>
                    <td className="mono">{s.dependent}</td>
                    <td className="mono">{s.referenced}</td>
                    <td>
                      {Math.round(s.containment * 100)}% <span className="muted small">({s.matched}/{s.dependentDistinct})</span>
                    </td>
                    <td className="muted small">{s.unmatchedExamples.join(', ')}</td>
                  </tr>
                ))}
                {links.suggestions.length === 0 && (
                  <tr>
                    <td colSpan={4} className="muted">
                      No hidden links found.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </>
        )}
      </div>
    </section>
  )
}
