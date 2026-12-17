import { useMemo, useState } from 'react'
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
      <svg viewBox={layout.viewBox} role="img" aria-label="Relationship graph">
        <g className="edges">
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
              onClick={() => node.ring !== 0 && onSelect(node.id)}
              role="button"
              tabIndex={0}
              onKeyDown={(e) => e.key === 'Enter' && node.ring !== 0 && onSelect(node.id)}
            >
              <circle r={node.ring === 0 ? 22 : 14} />
              <text y={node.ring === 0 ? 38 : 28} textAnchor="middle" className="node-label">
                {truncate(node.displayName, node.ring === 0 ? 32 : 20)}
              </text>
              <title>{`${node.type}: ${node.displayName}${node.status ? ` (${node.status})` : ''}`}</title>
            </g>
          ))}
          {layout.overflow.map((group) => (
            <g key={`${group.type}-${group.x}`} className={`node overflow type-${group.type.toLowerCase()}`} transform={`translate(${group.x}, ${group.y})`}>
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

function truncate(text: string, max: number): string {
  return text.length > max ? `${text.slice(0, max - 1)}…` : text
}
