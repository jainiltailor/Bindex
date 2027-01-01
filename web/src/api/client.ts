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

export type ActivityEntry = {
  id: number
  occurredAt: string
  eventType: string
  source: string | null
  actorId: string
  actorName: string | null
  targetId: string | null
  targetName: string | null
  role: 'actor' | 'target'
  details: Record<string, unknown> | null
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

export type ChainHead = {
  eventId: number
  hash: string
}

export type ChainVerification = {
  isValid: boolean
  eventsChecked: number
  firstBrokenEventId: number | null
  anchorEventId: number | null
  head: ChainHead | null
  problem: string | null
}

export type SourceRow = {
  recordId: string
  source: string
  sourceKind: string
  sourceObject: string
  rowKey: string
  extractedAt: string
}

export type LinkProvenance = {
  kind: 'Edge' | 'Grant'
  id: string
  derivation: string
  confidence: number
  ruleId: string | null
  validFrom: string
  validTo: string | null
  evidence: SourceRow[]
}

export type PolicyFinding = {
  id: string
  ruleId: string
  severity: 'high' | 'medium' | 'low'
  message: string
  subject: Entity | null
  subjectId: string
  firstSeenAt: string
  lastSeenAt: string
  resolvedAt: string | null
}

export type PolicySummary = { ruleId: string; severity: string; count: number }

export type PolicyRun = { at: string; newFindings: number; stillOpen: number; resolved: number }

export type ReportDefinition = { name: string; title: string; description: string; columns: string[] }

export type ReportData = { name: string; title: string; generatedAt: string; columns: string[]; rows: Record<string, string>[] }

export type Overview = {
  entities: Record<EntityType, number>
  relationships: Record<string, number>
  grants: number
  openFindings: { high: number; medium: number; low: number }
  openReview: number
  sources: { name: string; kind: string; enabled: boolean; paused: boolean; lastStatus: string | null; lastSyncAt: string | null }[]
  lastChangeAt: string | null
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

export type Source = {
  id: string
  name: string
  kind: 'sqlserver' | 'postgres' | 'csv' | 'rest' | 'entra'
  connectionRef: string | null
  settings: Record<string, unknown>
  enabled: boolean
  scheduleMinutes: number
  pausedReason: string | null
  lastSyncAt: string | null
  lastStatus: string | null
  lastError: string | null
  mappingYaml: string | null
}

export type SourceRequest = {
  name: string
  kind: string
  connectionRef?: string
  settings?: Record<string, unknown>
  mappingYaml: string
  scheduleMinutes: number
  enabled: boolean
}

export type ColumnChoice = { role: string; column: string; expression: string; confidence: number; reason: string }

export type EntityTypeSuggestion = {
  type: EntityType
  confidence: number
  reasons: string[]
  key: ColumnChoice
  matchKeys: ColumnChoice[]
  displayName: ColumnChoice | null
  status: ColumnChoice | null
  attributes: ColumnChoice[]
}

export type SourceObjectRef = { schema: string | null; name: string }

export type ObjectSuggestion = { sourceObject: SourceObjectRef; rowsProfiled: number; suggestions: EntityTypeSuggestion[] }

export type MappingError = { path: string; message: string }

export type MappingSuggestions = { objects: ObjectSuggestion[]; draftYaml: string; draftErrors: MappingError[] }

export type EntityRuleInput = {
  type: EntityType
  from: string
  key: string
  match?: Record<string, string>
  displayName?: string
  status?: string
  attributes?: Record<string, string>
}

export type PreviewEntity = {
  type: EntityType
  key: string
  matchKeys: Record<string, string>
  displayName: string
  status: string | null
  attributes: Record<string, string | null>
  sourceObject: string
  rowKey: string
}

export type MappingPreview = {
  errors: MappingError[]
  rowsRead: number
  entities: PreviewEntity[]
  relationships: number
  grants: number
  issues: { rulePath: string; sourceObject: string; rowKey: string; message: string }[]
}

export const objectName = (o: SourceObjectRef) => (o.schema ? `${o.schema}.${o.name}` : o.name)

export type ConnectionTest = { succeeded: boolean; message: string; elapsed: string }

export type SyncRun = {
  at: string
  applied: boolean
  skippedReason: string | null
  sources: { source: string; status: string; message: string | null; rows: number; mappingIssues: number }[]
  report: DemoSyncResult['report'] | null
  conflicts: number
  reviewItems: number
}

export type EffectiveGrant = { grant: Grant; via: Entity[]; wildcard: boolean }

export type EffectiveAccess = { principal: Entity; groups: Entity[]; grants: EffectiveGrant[]; truncated: boolean }

export type AccessHolder = { entity: Entity; grant: Grant; via: Entity[]; wildcard: boolean }

export type ReviewItem = {
  id: string
  kind: string
  description: string
  source: string | null
  sourceObject: string | null
  rowKey: string | null
  status: 'open' | 'dismissed' | 'resolved'
  firstSeen: string
  lastSeen: string
  closedAt: string | null
}

export type ReviewSummary = { kind: string; status: string; count: number }

export type LinkSuggestion = {
  dependent: string
  referenced: string
  containment: number
  dependentDistinct: number
  matched: number
  unmatchedExamples: string[]
  explanation: string
}

export type LinkDiscovery = {
  columnsScanned: number
  sourcesScanned: string[]
  failures: Record<string, string>
  suggestions: LinkSuggestion[]
}

export type Role = 'Admin' | 'Mapper' | 'Auditor' | 'Viewer'
export const roles: Role[] = ['Admin', 'Mapper', 'Auditor', 'Viewer']

export type Me = {
  id: string
  userName: string
  displayName: string
  role: Role
  authDisabled: boolean
}

export type AuthStatus = {
  setupRequired: boolean
  mode: 'Local' | 'Disabled'
  singleSignOn?: boolean
  singleSignOnText?: string | null
}

export type PlatformUser = {
  id: string
  userName: string
  displayName: string
  role: Role
  isDisabled: boolean
  isLocked: boolean
  createdAt: string
  lastSignInAt: string | null
}

/** Fired when the API answers 401 to a signed-in call, so the app can show the sign-in page again. */
export const unauthorizedEvent = 'bindex:unauthorized'

export class ApiError extends Error {
  readonly status: number

  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

export type AlertChannel = { name: string; configured: boolean; target: string | null; problems: string[] }
export type AlertTest = { channel: string; delivered: boolean; error: string | null }

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  // Every call carries the client header; the API refuses changes without it (another site cannot add it).
  const headers = new Headers(init?.headers)
  headers.set('X-Bindex-Client', 'web')
  const response = await fetch(`/api${path}`, { ...init, headers })
  if (response.status === 204) return undefined as T
  if (response.status === 401 && !path.startsWith('/auth/')) {
    window.dispatchEvent(new Event(unauthorizedEvent))
  }
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    try {
      const problem = (await response.json()) as { title?: string; detail?: string; error?: string; errors?: Record<string, string[]> }
      const fieldErrors = problem.errors ? Object.entries(problem.errors).map(([field, list]) => `${field}: ${list.join(' ')}`) : []
      message = fieldErrors.length > 0 ? fieldErrors.join('\n') : (problem.error ?? problem.detail ?? problem.title ?? message)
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
  access: (id: string, asOf?: string) => request<EffectiveAccess>(`/entities/${id}/access${query({ asOf })}`),
  holders: (id: string, asOf?: string) => request<AccessHolder[]>(`/entities/${id}/holders${query({ type: 'User', asOf })}`),
  timeline: (id: string) => request<AuditEntry[]>(`/entities/${id}/timeline`),
  activity: (id: string, limit = 50) => request<ActivityEntry[]>(`/entities/${id}/activity?limit=${limit}`),
  entitySources: (id: string) => request<SourceRow[]>(`/entities/${id}/sources`),
  edgeEvidence: (id: string) => request<LinkProvenance>(`/edges/${id}/evidence`),
  grantEvidence: (id: string) => request<LinkProvenance>(`/grants/${id}/evidence`),
  audit: (limit = 50, beforeId?: number) => request<AuditEntry[]>(`/audit${query({ limit, beforeId })}`),
  verify: () => request<ChainVerification>('/audit/verify'),
  loadDemo: (day: 1 | 2) => request<DemoSyncResult>(`/demo/sync?day=${day}`, { method: 'POST' }),
  sources: () => request<Source[]>('/sources'),
  source: (id: string) => request<Source>(`/sources/${id}`),
  createSource: (body: SourceRequest) => request<Source>('/sources', json('POST', body)),
  updateSource: (id: string, body: SourceRequest) => request<Source>(`/sources/${id}`, json('PUT', body)),
  deleteSource: (id: string) => request<void>(`/sources/${id}`, { method: 'DELETE' }),
  testSource: (id: string) => request<ConnectionTest>(`/sources/${id}/test`, { method: 'POST' }),
  resumeSource: (id: string) => request<Source>(`/sources/${id}/resume`, { method: 'POST' }),
  suggestMapping: (id: string) => request<MappingSuggestions>(`/sources/${id}/suggestions`, { method: 'POST' }),
  previewMapping: (id: string, mappingYaml: string, limit = 20) =>
    request<MappingPreview>(`/sources/${id}/preview`, json('POST', { mappingYaml, limit })),
  draftMapping: (source: string, entities: EntityRuleInput[]) =>
    request<{ yaml: string; errors: MappingError[] }>('/mappings/draft', json('POST', { source, entities })),
  syncNow: () => request<SyncRun>('/sync', { method: 'POST' }),
  review: (status = 'open', kind?: string) => request<ReviewItem[]>(`/review${query({ status, kind })}`),
  reviewSummary: () => request<ReviewSummary[]>('/review/summary'),
  dismiss: (id: string) => request<ReviewItem>(`/review/${id}/dismiss`, { method: 'POST' }),
  reopen: (id: string) => request<ReviewItem>(`/review/${id}/reopen`, { method: 'POST' }),
  discoverLinks: () => request<LinkDiscovery>('/discovery/links', { method: 'POST' }),
  findings: (status: 'open' | 'resolved' = 'open', rule?: string) =>
    request<PolicyFinding[]>(`/policy/findings${query({ status, rule })}`),
  policySummary: () => request<PolicySummary[]>('/policy/summary'),
  evaluatePolicies: () => request<PolicyRun>('/policy/evaluate', { method: 'POST' }),
  alertChannels: () => request<AlertChannel[]>('/admin/alerts'),
  testAlert: (channel: string) => request<AlertTest>(`/admin/alerts/${encodeURIComponent(channel)}/test`, { method: 'POST' }),
  reports: () => request<ReportDefinition[]>('/reports'),
  report: (name: string) => request<ReportData>(`/reports/${name}?format=json`),
  reportCsvUrl: (name: string) => `/api/reports/${name}?format=csv`,
  overview: () => request<Overview>('/overview'),
  authStatus: () => request<AuthStatus>('/auth/status'),
  me: () => request<Me>('/auth/me'),
  login: (userName: string, password: string) => request<Me>('/auth/login', json('POST', { userName, password })),
  setup: (userName: string, displayName: string, password: string) =>
    request<Me>('/auth/setup', json('POST', { userName, displayName, password })),
  logout: () => request<void>('/auth/logout', { method: 'POST' }),
  users: () => request<PlatformUser[]>('/users'),
  createUser: (body: { userName: string; displayName: string; password: string; role: Role }) =>
    request<PlatformUser>('/users', json('POST', body)),
  updateUser: (id: string, body: { role?: Role; isDisabled?: boolean; displayName?: string }) =>
    request<PlatformUser>(`/users/${id}`, json('PATCH', body)),
  setPassword: (id: string, password: string) => request<PlatformUser>(`/users/${id}/password`, json('POST', { password })),
}

function json(method: string, body: unknown): RequestInit {
  return { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
}
