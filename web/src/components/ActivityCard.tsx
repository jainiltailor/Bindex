import { useEffect, useState } from 'react'
import { api, type ActivityEntry } from '../api/client'
import { formatDateTime, humanise } from '../lib/format'

type Props = { entityId: string; onSelect: (id: string) => void }

/** Recent native activity (sign-ins, check-outs) where this entity was the actor or the target. */
export function ActivityCard({ entityId, onSelect }: Props) {
  const [state, setState] = useState<{ key: string; entries: ActivityEntry[] } | { key: string; error: string } | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .activity(entityId)
      .then((entries) => !cancelled && setState({ key: entityId, entries }))
      .catch((e: unknown) => !cancelled && setState({ key: entityId, error: e instanceof Error ? e.message : 'Failed to load' }))
    return () => {
      cancelled = true
    }
  }, [entityId])

  if (state === null || state.key !== entityId) return <p className="muted">Loading activity…</p>
  if ('error' in state) return <p className="error" role="alert">{state.error}</p>
  if (state.entries.length === 0) {
    return <p className="muted">No activity recorded. Map event rows under <code>activity</code> to see sign-ins and similar events here.</p>
  }

  return (
    <table className="grants">
      <thead>
        <tr>
          <th scope="col">When</th>
          <th scope="col">Event</th>
          <th scope="col">With</th>
          <th scope="col">Source</th>
        </tr>
      </thead>
      <tbody>
        {state.entries.map((a) => {
          const otherId = a.role === 'actor' ? a.targetId : a.actorId
          const otherName = a.role === 'actor' ? a.targetName : a.actorName
          return (
            <tr key={a.id}>
              <td>{formatDateTime(a.occurredAt)}</td>
              <td>{humanise(a.eventType)}</td>
              <td>
                {otherId ? (
                  <button type="button" className="link" onClick={() => onSelect(otherId)}>
                    {otherName ?? 'unknown'}
                  </button>
                ) : (
                  <span className="muted">—</span>
                )}
              </td>
              <td>{a.source ?? ''}</td>
            </tr>
          )
        })}
      </tbody>
    </table>
  )
}
