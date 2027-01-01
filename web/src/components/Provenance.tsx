import { useEffect, useState } from 'react'
import { api, type Entity, type Grant, type Graph, type LinkProvenance, type SourceRow } from '../api/client'
import { formatDateTime } from '../lib/format'

type Props = {
  entity: Entity
  graph: Graph
  grants: Grant[]
}

type Link = { kind: 'Edge' | 'Grant'; id: string; label: string }

/** Answers "why is this here?": the source rows behind the entity and behind each of its links. */
export function Provenance({ entity, graph, grants }: Props) {
  const [rows, setRows] = useState<{ key: string; rows: SourceRow[] } | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [open, setOpen] = useState<string | null>(null)
  const [details, setDetails] = useState<Record<string, LinkProvenance>>({})

  useEffect(() => {
    let cancelled = false
    api
      .entitySources(entity.id)
      .then((r) => !cancelled && setRows({ key: entity.id, rows: r }))
      .catch((e: unknown) => !cancelled && setError(e instanceof Error ? e.message : 'Failed to load'))
    return () => {
      cancelled = true
    }
  }, [entity.id])

  const names = new Map(graph.nodes.map((n) => [n.id, n.displayName]))
  const links: Link[] = [
    ...graph.edges
      .filter((e) => e.from === entity.id || e.to === entity.id)
      .map((e) => ({
        kind: 'Edge' as const,
        id: e.id,
        label: `${names.get(e.from) ?? 'unknown'} ${e.type.replace(/_/g, ' ').toLowerCase()} ${names.get(e.to) ?? 'unknown'}`,
      })),
    ...grants.map((g) => ({
      kind: 'Grant' as const,
      id: g.id,
      label: `${g.principal?.displayName ?? 'unknown'} can ${g.privilege} ${g.resource?.displayName ?? 'unknown'}`,
    })),
  ]

  function toggle(link: Link) {
    if (open === link.id) {
      setOpen(null)
      return
    }
    setOpen(link.id)
    if (details[link.id]) return
    const load = link.kind === 'Edge' ? api.edgeEvidence(link.id) : api.grantEvidence(link.id)
    load
      .then((p) => setDetails((d) => ({ ...d, [link.id]: p })))
      .catch((e: unknown) => setError(e instanceof Error ? e.message : 'Failed to load'))
  }

  const current = rows && rows.key === entity.id ? rows.rows : null

  return (
    <>
      <h3>Why is this here?</h3>
      {error && <p className="error" role="alert">{error}</p>}
      <p className="muted">Source rows that describe {entity.displayName}:</p>
      {current === null ? (
        <p className="muted">Loading…</p>
      ) : current.length === 0 ? (
        <p className="muted">No source rows recorded.</p>
      ) : (
        <SourceRows rows={current} />
      )}

      {links.length > 0 && (
        <>
          <p className="muted">Links, and the evidence behind each:</p>
          <ul className="provenance-links">
            {links.map((link) => (
              <li key={link.id}>
                <button className="link" onClick={() => toggle(link)} aria-expanded={open === link.id}>
                  {open === link.id ? '▾' : '▸'} {link.label}
                </button>
                {open === link.id && <LinkDetails detail={details[link.id]} />}
              </li>
            ))}
          </ul>
        </>
      )}
    </>
  )
}

function LinkDetails({ detail }: { detail: LinkProvenance | undefined }) {
  if (!detail) return <p className="muted">Loading…</p>
  return (
    <div className="provenance-detail">
      <p>
        <strong>{detail.derivation}</strong> · confidence {detail.confidence.toFixed(2)}
        {detail.ruleId && <> · rule {detail.ruleId}</>} · since {formatDateTime(detail.validFrom)}
      </p>
      {detail.evidence.length === 0 ? <p className="muted">No evidence recorded.</p> : <SourceRows rows={detail.evidence} />}
    </div>
  )
}

function SourceRows({ rows }: { rows: SourceRow[] }) {
  return (
    <table className="grants">
      <thead>
        <tr>
          <th scope="col">Source</th>
          <th scope="col">Object</th>
          <th scope="col">Row key</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => (
          <tr key={r.recordId}>
            <td>{r.source}</td>
            <td className="mono">{r.sourceObject}</td>
            <td className="mono">{r.rowKey}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
