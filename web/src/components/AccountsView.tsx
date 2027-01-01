import { useEffect, useState, type FormEvent } from 'react'
import { api, roles, type AlertChannel, type PlatformUser, type Role } from '../api/client'
import { formatDateTime } from '../lib/format'

const roleHelp: Record<Role, string> = {
  Admin: 'everything, including accounts',
  Mapper: 'sources, mappings, syncs and review',
  Auditor: 'read, plus audit export and reports',
  Viewer: 'read only',
}

/** Administrators manage who can sign in to Bindex and what they may do. */
export function AccountsView({ currentUserId }: { currentUserId: string }) {
  const [users, setUsers] = useState<PlatformUser[]>([])
  const [version, setVersion] = useState(0)
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    api.users().then(setUsers).catch((e: unknown) => setMessage(e instanceof Error ? e.message : 'Could not load accounts'))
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

  function resetPassword(user: PlatformUser) {
    const password = window.prompt(`New password for ${user.userName} (at least 12 characters):`)
    if (!password) return
    void run(async () => (await api.setPassword(user.id, password), `Password reset for ${user.userName}. Their sessions have ended.`))
  }

  return (
    <section>
      <div className="card">
        <div className="card-head">
          <h2>Accounts</h2>
        </div>
        <p className="muted">
          People who can sign in to Bindex. Roles:{' '}
          {roles.map((r, i) => (
            <span key={r}>
              <strong>{r}</strong> ({roleHelp[r]}){i < roles.length - 1 ? ', ' : '.'}
            </span>
          ))}
        </p>
        {message && <p className="notice" role="status">{message}</p>}
        <table className="sources">
          <thead>
            <tr>
              <th scope="col">User</th>
              <th scope="col">Role</th>
              <th scope="col">Status</th>
              <th scope="col">Last sign-in</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {users.map((u) => (
              <tr key={u.id}>
                <td>
                  <div>{u.displayName}</div>
                  <div className="muted mono">{u.userName}</div>
                </td>
                <td>
                  <select
                    value={u.role}
                    disabled={busy}
                    onChange={(e) => run(async () => (await api.updateUser(u.id, { role: e.target.value as Role }), `${u.userName} is now ${e.target.value}.`))}
                  >
                    {roles.map((r) => (
                      <option key={r} value={r}>
                        {r}
                      </option>
                    ))}
                  </select>
                </td>
                <td>
                  {u.isDisabled ? <span className="badge bad">disabled</span> : u.isLocked ? <span className="badge warn">locked</span> : <span className="badge ok">active</span>}
                </td>
                <td>{u.lastSignInAt ? formatDateTime(u.lastSignInAt) : 'never'}</td>
                <td>
                  <div className="row-actions">
                    <button className="link" disabled={busy} onClick={() => resetPassword(u)}>
                      Reset password
                    </button>
                    {u.id !== currentUserId && (
                      <button
                        className={u.isDisabled ? 'link' : 'link danger'}
                        disabled={busy}
                        onClick={() =>
                          run(async () => (await api.updateUser(u.id, { isDisabled: !u.isDisabled }), `${u.userName} ${u.isDisabled ? 'enabled' : 'disabled'}.`))
                        }
                      >
                        {u.isDisabled ? 'Enable' : 'Disable'}
                      </button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="card">
        <h3>Add an account</h3>
        <AddAccountForm onSaved={(name) => run(async () => `Account ${name} created.`)} />
      </div>
      <AlertsCard />
      <div className="card">
        <h3>Support</h3>
        <p className="muted">
          A diagnostics bundle holds versions, health checks, configuration with every secret redacted, database migrations,
          source status, row counts and recent logs. It holds no graph data, audit events, accounts or keys. Review it before
          sending it to anyone.
        </p>
        <div className="actions">
          <a className="button" href="/api/admin/diagnostics" download>
            Download diagnostics bundle
          </a>
        </div>
      </div>
    </section>
  )
}

const channelLabels: Record<string, string> = { webhook: 'Webhook', email: 'Email' }

/** Shows each alert channel's set-up and sends a test message on request. */
function AlertsCard() {
  const [channels, setChannels] = useState<AlertChannel[] | null>(null)
  const [results, setResults] = useState<Record<string, string>>({})
  const [sending, setSending] = useState<string | null>(null)

  useEffect(() => {
    api.alertChannels().then(setChannels).catch(() => setChannels([]))
  }, [])

  async function test(name: string) {
    setSending(name)
    try {
      const result = await api.testAlert(name)
      setResults((r) => ({ ...r, [name]: result.delivered ? 'Test message sent.' : `Not sent: ${result.error ?? 'unknown error'}` }))
    } catch (e) {
      setResults((r) => ({ ...r, [name]: e instanceof Error ? e.message : 'Could not send a test' }))
    } finally {
      setSending(null)
    }
  }

  return (
    <div className="card">
      <h3>Alerts</h3>
      <p className="muted">
        New policy findings are announced on every configured channel. Channels are set in the server configuration under{' '}
        <code>Bindex:Policies</code> (see docs/policies.md).
      </p>
      {channels === null ? (
        <p className="muted">Loading…</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th scope="col">Channel</th>
              <th scope="col">Status</th>
              <th scope="col">Sends to</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {channels.map((c) => (
              <tr key={c.name}>
                <td>{channelLabels[c.name] ?? c.name}</td>
                <td>
                  {!c.configured ? 'Off' : c.problems.length > 0 ? `Needs attention: ${c.problems.join(' ')}` : 'On'}
                </td>
                <td>{c.target ?? '—'}</td>
                <td>
                  <button disabled={!c.configured || sending !== null} onClick={() => void test(c.name)}>
                    {sending === c.name ? 'Sending…' : 'Send test'}
                  </button>
                  {results[c.name] && (
                    <span role="status" className="muted">
                      {' '}
                      {results[c.name]}
                    </span>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  )
}

function AddAccountForm({ onSaved }: { onSaved: (name: string) => void }) {
  const [userName, setUserName] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [role, setRole] = useState<Role>('Viewer')
  const [error, setError] = useState<string | null>(null)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setError(null)
    try {
      await api.createUser({ userName, displayName: displayName || userName, password, role })
      onSaved(userName)
      setUserName('')
      setDisplayName('')
      setPassword('')
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not create the account')
    }
  }

  return (
    <form className="source-form" onSubmit={submit}>
      <label>
        User name
        <input value={userName} onChange={(e) => setUserName(e.target.value)} required minLength={3} />
      </label>
      <label>
        Display name
        <input value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
      </label>
      <label>
        Initial password
        <input type="password" autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required minLength={12} />
      </label>
      <label>
        Role
        <select value={role} onChange={(e) => setRole(e.target.value as Role)}>
          {roles.map((r) => (
            <option key={r} value={r}>
              {r}
            </option>
          ))}
        </select>
      </label>
      {error && <p className="error wide">{error}</p>}
      <div className="actions wide">
        <button type="submit">Create account</button>
      </div>
    </form>
  )
}
