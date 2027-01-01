import { useMemo, useState, type KeyboardEvent } from 'react'
import type { Graph } from '../api/client'
import { radialLayout } from '../lib/layout'

type Props = {
  graph: Graph
  onSelect: (id: string) => void
}

export function GraphView({ graph, onSelect }: Props) {
  const layout = useMemo(() => radialLayout(graph.focal, graph.nodes, graph.edges), [graph])
  const [hovered, setHovered] = useState<string | null>(null)
  const position = new Map(layout.nodes.map((n) => [n.id, n]))

  return (
    <div className="graph">
      <svg viewBox={layout.viewBox} role="group" aria-label="Relationship graph. Tab moves between related entities; the same relationships are listed below.">
        <g className="edges" aria-hidden="true">
          {graph.edges.map((edge) => {
            const a = position.get(edge.from)
            const b = position.get(edge.to)
            if (!a || !b) return null
            const active = hovered === edge.from || hovered === edge.to
            return (
              <g key={edge.id}>
                <line
                  x1={a.x}
                  y1={a.y}
                  x2={b.x}
                  y2={b.y}
                  className={`edge ${edge.confidence < 1 ? 'edge-inferred' : ''} ${active ? 'edge-active' : ''}`}
                >
                  <title>{`${edge.type} · ${edge.derivation} · confidence ${edge.confidence}`}</title>
                </line>
                {active && (
                  <text x={(a.x + b.x) / 2} y={(a.y + b.y) / 2 - 4} className="edge-label" textAnchor="middle">
                    {edge.type}
                  </text>
                )}
              </g>
            )
          })}
        </g>
        <g className="nodes">
          {layout.nodes.map((node) => (
            <g
              key={node.id}
              className={`node type-${node.type.toLowerCase()} ${node.ring === 0 ? 'node-focal' : ''}`}
              transform={`translate(${node.x}, ${node.y})`}
              onMouseEnter={() => setHovered(node.id)}
              onMouseLeave={() => setHovered(null)}
              onFocus={() => setHovered(node.id)}
              onBlur={() => setHovered(null)}
              onClick={() => node.ring !== 0 && onSelect(node.id)}
              {...(node.ring === 0
                ? { 'aria-label': `${node.type} ${node.displayName}, shown in the centre` }
                : {
                    role: 'button',
                    tabIndex: 0,
                    'aria-label': `Open ${node.type.toLowerCase()} ${node.displayName}${node.status ? `, ${node.status}` : ''}`,
                    onKeyDown: (e: KeyboardEvent) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault()
                        onSelect(node.id)
                      }
                    },
                  })}
            >
              <circle r={node.ring === 0 ? 22 : 14} />
              <text y={node.ring === 0 ? 38 : 28} textAnchor="middle" className="node-label">
                {truncate(node.displayName, node.ring === 0 ? 32 : 20)}
              </text>
              <title>{`${node.type}: ${node.displayName}${node.status ? ` (${node.status})` : ''}`}</title>
            </g>
          ))}
          {layout.overflow.map((group) => (
            <g
              key={`${group.type}-${group.x}`}
              className={`node overflow type-${group.type.toLowerCase()}`}
              transform={`translate(${group.x}, ${group.y})`}
              aria-label={`${group.count} more ${group.type.toLowerCase()}s not drawn`}
            >
              <circle r={18} />
              <text y={5} textAnchor="middle" className="overflow-count">
                +{group.count}
              </text>
              <text y={34} textAnchor="middle" className="node-label">
                more {group.type.toLowerCase()}s
              </text>
            </g>
          ))}
        </g>
      </svg>
      <RelationshipList graph={graph} onSelect={onSelect} />
      <div className="graph-legend">
        <span><i className="swatch type-user" />User</span>
        <span><i className="swatch type-group" />Group</span>
        <span><i className="swatch type-device" />Device</span>
        <span><i className="swatch type-application" />Application</span>
        <span><i className="swatch type-resource" />Resource</span>
        <span><i className="dash" />Found via a match key</span>
        {graph.truncated && <span className="warning">Showing the first {graph.nodes.length} entities</span>}
      </div>
    </div>
  )
}

/** The graph's relationships as a table: the same information for screen readers, keyboards and copying. */
function RelationshipList({ graph, onSelect }: Props) {
  const names = new Map(graph.nodes.map((n) => [n.id, n]))
  const label = (id: string) => {
    const node = names.get(id)
    if (!node) return <span className="muted">not shown</span>
    if (id === graph.focal) return <span>{node.displayName}</span>
    return (
      <button className="link" onClick={() => onSelect(id)}>
        {node.displayName}
      </button>
    )
  }

  return (
    <details className="relationship-list">
      <summary>List the {graph.edges.length} relationships</summary>
      <table>
        <thead>
          <tr>
            <th scope="col">From</th>
            <th scope="col">Relationship</th>
            <th scope="col">To</th>
            <th scope="col">How it was found</th>
          </tr>
        </thead>
        <tbody>
          {graph.edges.map((edge) => (
            <tr key={edge.id}>
              <td>{label(edge.from)}</td>
              <td>{edge.type}</td>
              <td>{label(edge.to)}</td>
              <td>
                {edge.derivation}
                {edge.confidence < 1 ? `, confidence ${edge.confidence}` : ''}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </details>
  )
}

function truncate(text: string, max: number): string {
  return text.length > max ? `${text.slice(0, max - 1)}…` : text
}
