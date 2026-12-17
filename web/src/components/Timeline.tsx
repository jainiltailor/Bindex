import type { AuditEntry } from '../api/client'
import { formatDateTime, humanise } from '../lib/format'

export function Timeline({ entries }: { entries: AuditEntry[] }) {
  if (entries.length === 0) return <p className="muted">No recorded changes.</p>
  return (
    <ol className="timeline">
      {entries.map((entry) => (
        <li key={entry.id} className={`event event-${entry.eventType}`}>
          <div className="event-head">
            <span className="event-type">{humanise(entry.eventType)}</span>
            <time dateTime={entry.occurredAt}>{formatDateTime(entry.occurredAt)}</time>
          </div>
          <p className="event-detail">{describe(entry)}</p>
        </li>
      ))}
    </ol>
  )
}

function describe(entry: AuditEntry): string {
  const state = entry.after ?? entry.before ?? {}
  if (entry.subjectKind === 'Edge') {
    return `${String(state.type ?? '')}: ${String(state.from ?? '')} → ${String(state.to ?? '')}`
  }
  if (entry.subjectKind === 'Grant') {
    return `${String(state.principal ?? '')} may ${String(state.privilege ?? '')} ${String(state.resource ?? '')}`
  }
  if (entry.eventType === 'entity_changed' && entry.before && entry.after) {
    const changes: string[] = []
    if (entry.before.status !== entry.after.status) changes.push(`status ${String(entry.before.status)} → ${String(entry.after.status)}`)
    if (entry.before.display_name !== entry.after.display_name) changes.push('name changed')
    if (JSON.stringify(entry.before.attributes) !== JSON.stringify(entry.after.attributes)) changes.push('attributes changed')
    return changes.join(', ')
  }
  return String(state.display_name ?? '')
}
