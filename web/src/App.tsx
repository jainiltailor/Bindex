import { useEffect, useState } from 'react'
import { api, type ApiInfo } from './api/client'
import { EntityView } from './components/EntityView'
import { HomeView } from './components/HomeView'
import { SearchPanel } from './components/SearchPanel'
import { ReviewView } from './components/ReviewView'
import { SourcesView } from './components/SourcesView'

// The current view lives in the URL hash (#/entity/<id>, #/sources), so views can be bookmarked and shared.
type View = { kind: 'home' } | { kind: 'sources' } | { kind: 'review' } | { kind: 'entity'; id: string }

function readHash(): View {
  const match = /^#\/entity\/([0-9a-f-]{36})$/i.exec(window.location.hash)
  if (match) return { kind: 'entity', id: match[1] }
  if (window.location.hash === '#/sources') return { kind: 'sources' }
  if (window.location.hash === '#/review') return { kind: 'review' }
  return { kind: 'home' }
}

function App() {
  const [view, setView] = useState<View>(readHash)
  const [info, setInfo] = useState<ApiInfo | null>(null)
  const [apiDown, setApiDown] = useState(false)
  const [refreshKey, setRefreshKey] = useState(0)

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
      <header className="topbar">
        <button className="brand" onClick={() => go({ kind: 'home' })}>
          Bindex
        </button>
        <span className="tagline">See who has what, on which device, and why.</span>
        <nav className="nav">
          <button className={view.kind === 'home' ? 'active' : ''} onClick={() => go({ kind: 'home' })}>
            Overview
          </button>
          <button className={view.kind === 'sources' ? 'active' : ''} onClick={() => go({ kind: 'sources' })}>
            Sources
          </button>
          <button className={view.kind === 'review' ? 'active' : ''} onClick={() => go({ kind: 'review' })}>
            Review
          </button>
        </nav>
        <span className={apiDown ? 'status bad' : 'status ok'}>
          {apiDown ? 'API unreachable' : info ? `v${info.version}` : '…'}
        </span>
      </header>
      <div className="layout">
        <SearchPanel selectedId={selected} onSelect={select} refreshKey={refreshKey} />
        <main>
          {view.kind === 'entity' && <EntityView id={view.id} onSelect={select} />}
          {view.kind === 'sources' && <SourcesView onDataChanged={dataChanged} />}
          {view.kind === 'review' && <ReviewView />}
          {view.kind === 'home' && <HomeView onDataChanged={dataChanged} />}
        </main>
      </div>
    </div>
  )
}

export default App
