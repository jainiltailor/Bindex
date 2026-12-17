// Typed client for the Bindex API. Every call goes to /api, which the dev server and nginx forward.

export type EntityType = 'User' | 'Device' | 'Application' | 'Group' | 'Resource'
export const entityTypes: EntityType[] = ['User', 'Device', 'Application', 'Group', 'Resource']

export type Entity = {
  id: string
  type: EntityType
  key: string
  displayName: string
  status: string | null
  attributes: Record<string, string | null>
  validFrom: string
  validTo: string | null
}

export type Edge = {
  id: string
  type: string
  from: string
  to: string
  derivation: string
  confidence: number
  validFrom: string
  validTo: string | null
}

export type Graph = {
  focal: string
  nodes: Entity[]
  edges: Edge[]
  truncated: boolean
}

export type Grant = {
  id: string
  principal: Entity | null
  privilege: string
  resource: Entity | null
  derivation: string
  confidence: number
  validFrom: string
  validTo: string | null
}

export type AuditEntry = {
  id: number
  occurredAt: string
  observedAt: string
  channel: string
  eventType: string
  subjectKind: string
  subjectId: string
  before: Record<string, unknown> | null
  after: Record<string, unknown> | null
  actor: string | null
}

export type ChainVerification = {
  isValid: boolean
  eventsChecked: number
  firstBrokenEventId: number | null
}

export type ApiInfo = { name: string; version: string; environment: string }

export type DemoSyncResult = {
  report: {
    entitiesAdded: number
    entitiesChanged: number
    entitiesRemoved: number
    edgesAdded: number
    edgesRemoved: number
    grantsAdded: number
    grantsRemoved: number
    auditEvents: number
  }
  review: number
  conflicts: number
  mappingIssues: number
}

export class ApiError extends Error {
  readonly status: number

  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(`/api${path}`, init)
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    try {
      const problem = (await response.json()) as { title?: string; detail?: string }
      message = problem.detail ?? problem.title ?? message
    } catch {
      // not JSON; keep the status text
    }
    throw new ApiError(response.status, message)
  }
  return (await response.json()) as T
}

function query(params: Record<string, string | number | undefined | null>): string {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') search.set(key, String(value))
  }
  const text = search.toString()
  return text ? `?${text}` : ''
}

export const api = {
  info: () => request<ApiInfo>('/info'),
  search: (q: string, type?: EntityType, limit = 50) =>
    request<Entity[]>(`/entities${query({ q, type, limit })}`),
  entity: (id: string, asOf?: string) => request<Entity>(`/entities/${id}${query({ asOf })}`),
  graph: (id: string, depth = 1, asOf?: string) =>
    request<Graph>(`/entities/${id}/graph${query({ depth, maxNodes: 200, asOf })}`),
  grants: (id: string, asOf?: string) => request<Grant[]>(`/entities/${id}/grants${query({ asOf })}`),
  timeline: (id: string) => request<AuditEntry[]>(`/entities/${id}/timeline`),
  audit: (limit = 50, beforeId?: number) => request<AuditEntry[]>(`/audit${query({ limit, beforeId })}`),
  verify: () => request<ChainVerification>('/audit/verify'),
  loadDemo: (day: 1 | 2) => request<DemoSyncResult>(`/demo/sync?day=${day}`, { method: 'POST' }),
}
