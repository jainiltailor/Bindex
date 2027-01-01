import { useEffect, useRef, useState } from 'react'
import { api, unauthorizedEvent, type ApiInfo, type Me } from './api/client'
import { AccountsView } from './components/AccountsView'
import { EntityView } from './components/EntityView'
import { FindingsView } from './components/FindingsView'
import { HomeView } from './components/HomeView'
import { ReportsView } from './components/ReportsView'
import { SearchPanel } from './components/SearchPanel'
import { ReviewView } from './components/ReviewView'
import { SignInView } from './components/SignInView'
import { SourcesView } from './components/SourcesView'

// The current view lives in the URL hash (#/entity/<id>, #/sources), so views can be bookmarked and shared.
type View = { kind: 'home' } | { kind: 'sources' } | { kind: 'review' } | { kind: 'findings' } | { kind: 'reports' } | { kind: 'accounts' } | { kind: 'entity'; id: string }

function readHash(): View {
  const match = /^#\/entity\/([0-9a-f-]{36})$/i.exec(window.location.hash)
  if (match) return { kind: 'entity', id: match[1] }
  if (window.location.hash === '#/sources') return { kind: 'sources' }
  if (window.location.hash === '#/review') return { kind: 'review' }
  if (window.location.hash === '#/findings') return { kind: 'findings' }
  if (window.location.hash === '#/reports') return { kind: 'reports' }
  if (window.location.hash === '#/accounts') return { kind: 'accounts' }
  return { kind: 'home' }
}

const viewTitles: Record<View['kind'], string> = {
  home: 'Overview',
  sources: 'Sources',
  review: 'Review',
  findings: 'Findings',
  reports: 'Reports',
  accounts: 'Accounts',
  entity: 'Entity',
}

const navItems: { kind: Exclude<View['kind'], 'entity'>; adminOnly?: boolean }[] = [
  { kind: 'home' },
  { kind: 'sources' },
  { kind: 'review' },
  { kind: 'findings' },
  { kind: 'reports' },
  { kind: 'accounts', adminOnly: true },
]

// undefined while checking; null when signed out.
type Session = { me: Me | null | undefined; setupRequired: boolean; singleSignOn?: string | null }

function App() {
  const [session, setSession] = useState<Session>({ me: undefined, setupRequired: false })

  useEffect(() => {
    const check = () =>
      api
        .me()
        .then((me) => setSession({ me, setupRequired: false }))
        .catch(() =>
          api
            .authStatus()
            .then((status) =>
              setSession({ me: null, setupRequired: status.setupRequired, singleSignOn: status.singleSignOn ? (status.singleSignOnText ?? 'Single sign-on') : null }),
            )
            .catch(() => setSession({ me: null, setupRequired: false })),
        )
    void check()
    window.addEventListener(unauthorizedEvent, check)
    return () => window.removeEventListener(unauthorizedEvent, check)
  }, [])

  if (session.me === undefined) {
    return (
      <p className="muted signin-wait" role="status">
        Loading…
      </p>
    )
  }
  if (session.me === null) {
    return (
      <SignInView
        setupRequired={session.setupRequired}
        singleSignOn={session.singleSignOn ?? null}
        onSignedIn={(me) => setSession({ me, setupRequired: false })}
      />
    )
  }
  return <Workspace me={session.me} onSignedOut={() => setSession({ me: null, setupRequired: false })} />
}

function Workspace({ me, onSignedOut }: { me: Me; onSignedOut: () => void }) {
  const [view, setView] = useState<View>(readHash)
  const [info, setInfo] = useState<ApiInfo | null>(null)
  const [apiDown, setApiDown] = useState(false)
  const [refreshKey, setRefreshKey] = useState(0)
  const mainRef = useRef<HTMLElement>(null)
  const firstView = useRef(true)

  // Name the page after the view, and move focus to the new content so screen readers and keyboards follow along.
  const viewKey = view.kind === 'entity' ? view.id : view.kind
  useEffect(() => {
    document.title = `${viewTitles[view.kind]} · Bindex`
    if (firstView.current) {
      firstView.current = false
      return
    }
    mainRef.current?.focus()
  }, [viewKey, view.kind])

  useEffect(() => {
    api.info().then(setInfo).catch(() => setApiDown(true))
    const onHash = () => setView(readHash())
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])

  function go(next: View) {
    window.location.hash = next.kind === 'entity' ? `/entity/${next.id}` : next.kind === 'home' ? '' : `/${next.kind}`
    setView(next)
  }

  const select = (id: string) => go({ kind: 'entity', id })
  const selected = view.kind === 'entity' ? view.id : null
  const dataChanged = () => setRefreshKey((k) => k + 1)

  return (
    <div className="app">
      <a className="skip-link" href="#main" onClick={(e) => (e.preventDefault(), mainRef.current?.focus())}>
        Skip to content
      </a>
      <header className="topbar">
        <button className="brand" aria-label="Bindex, go to Overview" onClick={() => go({ kind: 'home' })}>
          Bindex
        </button>
        <span className="tagline">See who has what, on which device, and why.</span>
        <nav className="nav" aria-label="Main">
          {navItems
            .filter((item) => !item.adminOnly || (me.role === 'Admin' && !me.authDisabled))
            .map((item) => (
              <button
                key={item.kind}
                className={view.kind === item.kind ? 'active' : ''}
                aria-current={view.kind === item.kind ? 'page' : undefined}
                onClick={() => go({ kind: item.kind })}
              >
                {viewTitles[item.kind]}
              </button>
            ))}
        </nav>
        <span className="user">
          {me.displayName} <span className="muted">· {me.role}</span>
          {!me.authDisabled && (
            <button className="link" onClick={() => void api.logout().finally(onSignedOut)}>
              Sign out
            </button>
          )}
        </span>
        <span className={apiDown ? 'status bad' : 'status ok'} role="status">
          {apiDown ? 'API unreachable' : info ? `v${info.version}` : '…'}
        </span>
      </header>
      <div className="layout">
        <SearchPanel selectedId={selected} onSelect={select} refreshKey={refreshKey} />
        <main id="main" ref={mainRef} tabIndex={-1}>
          {view.kind === 'entity' && <EntityView id={view.id} onSelect={select} />}
          {view.kind === 'sources' && <SourcesView onDataChanged={dataChanged} />}
          {view.kind === 'review' && <ReviewView />}
          {view.kind === 'findings' && <FindingsView onSelect={select} />}
          {view.kind === 'reports' && <ReportsView />}
          {view.kind === 'accounts' && <AccountsView currentUserId={me.id} />}
          {view.kind === 'home' && <HomeView onDataChanged={dataChanged} onNavigate={(kind) => go({ kind })} />}
        </main>
      </div>
    </div>
  )
}

export default App
