import type { Edge, Entity, EntityType } from '../api/client'

export type PlacedNode = Entity & { x: number; y: number; ring: number }

export type GroupedOverflow = { type: EntityType; count: number; x: number; y: number }

export type Layout = {
  nodes: PlacedNode[]
  overflow: GroupedOverflow[]
  /** SVG viewBox cropped to the rings actually drawn, so a small neighbourhood fills the frame. */
  viewBox: string
}

const typeOrder: EntityType[] = ['User', 'Group', 'Device', 'Application', 'Resource']

/**
 * Radial layout: the focal entity in the centre, its direct neighbours on the first ring, everything
 * further out on the second. Neighbours are sorted by type so each type forms an arc. When a ring
 * would hold more than `maxPerRing` nodes, the extra ones are collapsed into one "+N" marker per type,
 * so the picture stays readable.
 */
export function radialLayout(focalId: string, nodes: Entity[], edges: Edge[], maxPerRing = 36): Layout {
  const size = 720
  const centre = size / 2
  const byId = new Map(nodes.map((n) => [n.id, n]))
  const focal = byId.get(focalId)
  if (!focal) return { nodes: [], overflow: [], viewBox: `0 0 ${size} ${size}` }

  const neighbours = new Set<string>()
  for (const edge of edges) {
    if (edge.from === focalId) neighbours.add(edge.to)
    if (edge.to === focalId) neighbours.add(edge.from)
  }

  const ring1 = sortByType([...neighbours].map((id) => byId.get(id)).filter((n): n is Entity => !!n))
  const ring2 = sortByType(nodes.filter((n) => n.id !== focalId && !neighbours.has(n.id)))

  const placed: PlacedNode[] = [{ ...focal, x: centre, y: centre, ring: 0 }]
  const overflow: GroupedOverflow[] = []
  placeRing(ring1, 170, 1)
  placeRing(ring2, 310, 2)

  const extent = (ring2.length > 0 ? 310 : 170) + 70
  return { nodes: placed, overflow, viewBox: `${centre - extent} ${centre - extent} ${2 * extent} ${2 * extent}` }

  function placeRing(ring: Entity[], radius: number, index: number) {
    const shown = ring.slice(0, maxPerRing)
    const hidden = ring.slice(maxPerRing)
    const slots = shown.length + countTypes(hidden)
    shown.forEach((node, i) => {
      const angle = (2 * Math.PI * i) / Math.max(slots, 1) - Math.PI / 2
      placed.push({ ...node, x: centre + radius * Math.cos(angle), y: centre + radius * Math.sin(angle), ring: index })
    })
    const counts = new Map<EntityType, number>()
    for (const node of hidden) counts.set(node.type, (counts.get(node.type) ?? 0) + 1)
    let slot = shown.length
    for (const type of typeOrder) {
      const count = counts.get(type)
      if (!count) continue
      const angle = (2 * Math.PI * slot) / Math.max(slots, 1) - Math.PI / 2
      overflow.push({ type, count, x: centre + radius * Math.cos(angle), y: centre + radius * Math.sin(angle) })
      slot++
    }
  }
}

function sortByType(nodes: Entity[]): Entity[] {
  return [...nodes].sort(
    (a, b) => typeOrder.indexOf(a.type) - typeOrder.indexOf(b.type) || a.displayName.localeCompare(b.displayName),
  )
}

function countTypes(nodes: Entity[]): number {
  return new Set(nodes.map((n) => n.type)).size
}
