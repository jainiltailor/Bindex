import { useState, type FormEvent } from 'react'
import { api, type Me } from '../api/client'

type Props = { setupRequired: boolean; singleSignOn?: string | null; onSignedIn: (me: Me) => void }

/** First-run setup (creates the first administrator) or the normal sign-in form. */
const signInProblems: Record<string, string> = {
  'no-role': 'You signed in with your organisation, but your account has no Bindex role. Ask an administrator to add you.',
  failed: 'Signing in with your organisation did not complete. Try again.',
}

export function SignInView({ setupRequired, singleSignOn, onSignedIn }: Props) {
  const ssoProblem = signInProblems[new URLSearchParams(window.location.search).get('signin') ?? '']
  const [userName, setUserName] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function submit(event: FormEvent) {
    event.preventDefault()
    setError(null)
    if (setupRequired && password !== confirm) {
      setError('The two passwords do not match.')
      return
    }
    setBusy(true)
    try {
      const me = setupRequired ? await api.setup(userName, displayName || userName, password) : await api.login(userName, password)
      onSignedIn(me)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Sign-in failed')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="signin">
      <div className="card">
        <h1>Bindex</h1>
        <p className="muted">
          {setupRequired
            ? 'Welcome. Create the first administrator account to finish setting up this server.'
            : 'Sign in to continue.'}
        </p>
        <form className="source-form" onSubmit={submit}>
          <label>
            User name
            <input autoComplete="username" value={userName} onChange={(e) => setUserName(e.target.value)} required minLength={3} />
          </label>
          {setupRequired && (
            <label>
              Display name
              <input value={displayName} onChange={(e) => setDisplayName(e.target.value)} placeholder="Your name" />
            </label>
          )}
          <label>
            Password
            <input
              type="password"
              autoComplete={setupRequired ? 'new-password' : 'current-password'}
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
              minLength={setupRequired ? 12 : 1}
            />
          </label>
          {setupRequired && (
            <label>
              Confirm password
              <input type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required />
            </label>
          )}
          {error && <p className="error wide">{error}</p>}
          <div className="actions wide">
            <button type="submit" disabled={busy}>
              {setupRequired ? 'Create administrator' : 'Sign in'}
            </button>
          </div>
        </form>
        {setupRequired && <p className="muted small">Passwords need at least 12 characters.</p>}
        {!setupRequired && singleSignOn && (
          <div className="sso">
            <p className="muted small">or</p>
            <a className="button" href={`/api/auth/oidc/login?returnUrl=${encodeURIComponent(window.location.pathname || '/')}`}>
              {singleSignOn}
            </a>
          </div>
        )}
        {ssoProblem && (
          <p className="error" role="alert">
            {ssoProblem}
          </p>
        )}
      </div>
    </div>
  )
}
