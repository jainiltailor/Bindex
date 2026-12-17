import type { EntityType } from '../api/client'

export function TypeBadge({ type }: { type: EntityType }) {
  return <span className={`badge type-${type.toLowerCase()}`}>{type}</span>
}
