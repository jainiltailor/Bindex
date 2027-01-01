import { useEffect, useState, type FormEvent } from 'react'
import { api, type Source, type SyncRun } from '../api/client'
import { formatDateTime } from '../lib/format'
import { MappingWizard } from './MappingWizard'

const exampleMapping = `version: 1
source: hr_export
entities:
  - type: User
    from: hr_export
    key: norm_email(work_email)
    match:
      login: norm_login(ad_login)
    display_name: first_name + ' ' + last_name
    status: status
`

type Props = { onDataChanged: () => void }

export function SourcesView({ onDataChanged }: Props) {
  const [sources, setSources] = useState<Source[]>([])
  const [version, setVersion] = useState(0)
  const [message, setMessage] = useState<string | null>(null)
  const [lastRun, setLastRun] = useState<SyncRun | null>(null)
  const [busy, setBusy] = useState(false)
  const [adding, setAdding] = useState(false)
  const [mapping, setMapping] = useState<Source | null>(null)

  useEffect(() => {
    api.sources().then(setSources).catch((e: unknown) => setMessage(e instanceof Error ? e.message : 'Could not load sources'))
  }, [version])

  async function run(action: () => Promise<string>) {
    setBusy(true)
    setMessage(null)
    try {
      setMessage(await action())
    } catch (e) {
      setMessage(e instanceof Error ? e.message : 'Something went wrong')
    } finally {
      setBusy(false)
      setVersion((v) => v + 1)
    }
  }

  return (
    <section>
      <div className="card">
        <div className="card-head">
          <h2>Sources</h2>
          <div className="actions inline">
            <button disabled={busy} onClick={() => setAdding((a) => !a)}>
              {adding ? 'Close' : 'Add source'}
            </button>
            <button
              disabled={busy || sources.length === 0}
              onClick={() =>
                run(async () => {
                  const result = await api.syncNow()
                  setLastRun(result)
                  if (result.applied) onDataChanged()
                  return result.applied
                    ? `Sync applied: ${result.report?.auditEvents ?? 0} changes recorded.`
                    : `Sync not applied: ${result.skippedReason ?? ''}`
                })
              }
            >
              Sync now
            </button>
          </div>
        </div>
        <p className="muted">
          Connection strings never go in here. A database source names a configuration key (for example{' '}
          <code>Sources:camera_ops</code>) whose value is set as an environment variable on the server.
        </p>
        {message && <p className="notice pre">{message}</p>}
        {adding && (
          <AddSourceForm
            onSaved={(saved, openWizard) => {
              setAdding(false)
              setVersion((v) => v + 1)
              if (openWizard) {
                setMapping(saved)
                setMessage(`Added ${saved.name}. Bindex is profiling it to suggest a mapping.`)
              } else {
                setMessage(`Added ${saved.name}. Test it, then sync.`)
              }
            }}
          />
        )}
        <table className="sources">
          <thead>
            <tr>
              <th scope="col">Name</th>
              <th scope="col">Kind</th>
              <th scope="col">Status</th>
              <th scope="col">Last sync</th>
              <th scope="col">Every</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {sources.map((s) => (
              <tr key={s.id}>
                <td>
                  <strong>{s.name}</strong>
                  {s.connectionRef && <div className="muted mono">{s.connectionRef}</div>}
                </td>
                <td>{s.kind}</td>
                <td>
                  <StatusBadge source={s} />
                  {(s.pausedReason ?? s.lastError) && <div className="muted small">{s.pausedReason ?? s.lastError}</div>}
                </td>
                <td>{s.lastSyncAt ? formatDateTime(s.lastSyncAt) : 'never'}</td>
                <td>{s.scheduleMinutes} min</td>
                <td>
                  <div className="row-actions">
                    <button
                      className="link"
                      disabled={busy}
                      onClick={() =>
                        run(async () => {
                          const t = await api.testSource(s.id)
                          return `${s.name}: ${t.succeeded ? 'connected' : 'failed'} · ${t.message}`
                        })
                      }
                    >
                      Test
                    </button>
                    <button className="link" disabled={busy} onClick={() => setMapping(s)}>
                      Map
                    </button>
                    {s.pausedReason && (
                      <button className="link" disabled={busy} onClick={() => run(async () => (await api.resumeSource(s.id), `Resumed ${s.name}.`))}>
                        Resume
                      </button>
                    )}
                    <button
                      className="link danger"
                      disabled={busy}
                      onClick={() => {
                        if (window.confirm(`Remove the source ${s.name}? Its data leaves the graph on the next sync.`)) {
                          void run(async () => (await api.deleteSource(s.id), `Removed ${s.name}.`))
                        }
                      }}
                    >
                      Remove
                    </button>
                  </div>
                </td>
              </tr>
            ))}
            {sources.length === 0 && (
              <tr>
                <td colSpan={6} className="muted">
                  No sources yet. Add one, or use the demo buttons on the home page.
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>

      {mapping && (
        <MappingWizard
          key={mapping.id}
          source={mapping}
          onClose={() => setMapping(null)}
          onSaved={() => {
            setMessage(`Saved the mapping for ${mapping.name}. Sync to apply it.`)
            setMapping(null)
            setVersion((v) => v + 1)
          }}
        />
      )}

      {lastRun && (
        <div className="card">
          <h3>Last run · {formatDateTime(lastRun.at)}</h3>
          <ul className="plain">
            {lastRun.sources.map((s) => (
              <li key={s.source}>
                <strong>{s.source}</strong>: {s.status}, {s.rows} rows{s.mappingIssues > 0 && `, ${s.mappingIssues} mapping issues`}
                {s.message && <div className="muted small">{s.message}</div>}
              </li>
            ))}
          </ul>
          {lastRun.applied && (
            <p className="muted">
              {lastRun.conflicts} identity conflicts, {lastRun.reviewItems} links waiting for review.
            </p>
          )}
        </div>
      )}
    </section>
  )
}

function StatusBadge({ source }: { source: Source }) {
  if (!source.enabled) return <span className="badge">disabled</span>
  if (source.pausedReason) return <span className="badge warn">paused</span>
  if (source.lastStatus === 'failed') return <span className="badge bad">failed</span>
  if (source.lastStatus === 'ok') return <span className="badge ok">ok</span>
  return <span className="badge">not synced</span>
}

function AddSourceForm({ onSaved }: { onSaved: (source: Source, openWizard: boolean) => void }) {
  const [name, setName] = useState('hr_export')
  const [kind, setKind] = useState('csv')
  const [connectionRef, setConnectionRef] = useState('')
  const [path, setPath] = useState('')
  const [keyColumns, setKeyColumns] = useState('employee_id')
  const [schedule, setSchedule] = useState(60)
  const [mapping, setMapping] = useState(exampleMapping)
  const [useWizard, setUseWizard] = useState(true)
  const [restSettings, setRestSettings] = useState(exampleRestSettings)
  const [tenantId, setTenantId] = useState('')
  const [clientId, setClientId] = useState('')
  const [includeSignIns, setIncludeSignIns] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(null)
    let settings: Record<string, unknown> = {}
    if (kind === 'csv') {
      settings = { path, key_columns: keyColumns.split(',').map((c) => c.trim()).filter(Boolean) }
    } else if (kind === 'entra') {
      settings = { tenant_id: tenantId.trim(), client_id: clientId.trim(), include_sign_ins: includeSignIns }
    } else if (kind === 'rest') {
      try {
        settings = JSON.parse(restSettings) as Record<string, unknown>
      } catch {
        setError('REST settings must be valid JSON.')
        return
      }
    }
    try {
      const saved = await api.createSource({
        name,
        kind,
        connectionRef: kind === 'csv' || (kind === 'rest' && !connectionRef) ? undefined : connectionRef,
        settings,
        mappingYaml: useWizard ? `version: 1\nsource: ${name}\n` : mapping,
        scheduleMinutes: schedule,
        enabled: true,
      })
      onSaved(saved, useWizard)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not save')
    }
  }

  return (
    <form className="source-form" onSubmit={submit}>
      <label>
        Name
        <input value={name} onChange={(e) => setName(e.target.value)} required pattern="[a-z0-9_]{1,64}" />
      </label>
      <label>
        Kind
        <select value={kind} onChange={(e) => setKind(e.target.value)}>
          <option value="csv">CSV file</option>
          <option value="sqlserver">SQL Server</option>
          <option value="postgres">PostgreSQL</option>
          <option value="rest">REST / JSON API</option>
          <option value="entra">Microsoft Entra ID</option>
        </select>
      </label>
      {kind === 'csv' ? (
        <>
          <label>
            File path on the server
            <input value={path} onChange={(e) => setPath(e.target.value)} required placeholder="/data/hr_export.csv" />
          </label>
          <label>
            Key columns
            <input value={keyColumns} onChange={(e) => setKeyColumns(e.target.value)} placeholder="employee_id" />
          </label>
        </>
      ) : kind === 'entra' ? (
        <>
          <label>
            Tenant ID or domain
            <input value={tenantId} onChange={(e) => setTenantId(e.target.value)} required placeholder="contoso.onmicrosoft.com" />
          </label>
          <label>
            Application (client) ID
            <input value={clientId} onChange={(e) => setClientId(e.target.value)} required />
          </label>
          <label>
            Client secret key
            <input value={connectionRef} onChange={(e) => setConnectionRef(e.target.value)} required placeholder="Sources:entra_id" />
          </label>
          <label className="inline-check">
            <input type="checkbox" checked={includeSignIns} onChange={(e) => setIncludeSignIns(e.target.checked)} />
            Also read sign-in logs (needs Entra ID P1 or P2)
          </label>
        </>
      ) : kind === 'rest' ? (
        <>
          <label>
            Token key (optional)
            <input value={connectionRef} onChange={(e) => setConnectionRef(e.target.value)} placeholder="Sources:directory" />
          </label>
          <label className="wide">
            API settings (JSON)
            <textarea rows={9} value={restSettings} onChange={(e) => setRestSettings(e.target.value)} spellCheck={false} />
          </label>
        </>
      ) : (
        <label>
          Connection key
          <input value={connectionRef} onChange={(e) => setConnectionRef(e.target.value)} required placeholder="Sources:camera_ops" />
        </label>
      )}
      <label>
        Sync every (minutes)
        <input type="number" min={5} max={10080} value={schedule} onChange={(e) => setSchedule(Number(e.target.value))} />
      </label>
      <fieldset className="wide">
        <legend>Mapping</legend>
        <label className="inline-check">
          <input type="radio" name="mapping-mode" checked={useWizard} onChange={() => setUseWizard(true)} />
          Suggest a mapping for me after saving (recommended)
        </label>
        <label className="inline-check">
          <input type="radio" name="mapping-mode" checked={!useWizard} onChange={() => setUseWizard(false)} />
          I'll write the mapping YAML myself
        </label>
      </fieldset>
      {!useWizard && (
        <label className="wide">
          Mapping (YAML)
          <textarea rows={14} value={mapping} onChange={(e) => setMapping(e.target.value)} spellCheck={false} />
        </label>
      )}
      {error && <p className="error pre wide">{error}</p>}
      <div className="actions wide">
        <button type="submit">Save source</button>
      </div>
    </form>
  )
}

const exampleRestSettings = `{
  "base_url": "https://graph.example.com/v1.0/",
  "objects": [
    {
      "name": "users",
      "path": "users?$select=id,mail,displayName,accountEnabled",
      "items_path": "value",
      "key": ["id"],
      "next_link_path": "@odata.nextLink"
    }
  ]
}`
