import { useEffect, useState } from 'react'
import { api, type ApiInfo } from './api/client'
import { EntityView } from './components/EntityView'
import { HomeView } from './components/HomeView'
import { SearchPanel } from './components/SearchPanel'

// The selected entity lives in the URL hash (#/entity/<id>), so views can be bookmarked and shared.
function readHash(): string | null {
  const match = /^#\/entity\/([0-9a-f-]{36})$/i.exec(window.location.hash)
  return match ? match[1] : null
}

function App() {
  const [selected, setSelected] = useState<string | null>(readHash)
  const [info, setInfo] = useState<ApiInfo | null>(null)
  const [apiDown, setApiDown] = useState(false)
  const [refreshKey, setRefreshKey] = useState(0)

  useEffect(() => {
    api.info().then(setInfo).catch(() => setApiDown(true))
    const onHash = () => setSelected(readHash())
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])

  function select(id: string | null) {
    window.location.hash = id ? `/entity/${id}` : ''
    setSelected(id)
  }

  return (
    <div className="app">
      <header className="topbar">
        <button className="brand" onClick={() => select(null)}>
          Bindex
        </button>
        <span className="tagline">See who has what, on which device, and why.</span>
        <span className={apiDown ? 'status bad' : 'status ok'}>
          {apiDown ? 'API unreachable' : info ? `v${info.version}` : '…'}
        </span>
      </header>
      <div className="layout">
        <SearchPanel selectedId={selected} onSelect={select} refreshKey={refreshKey} />
        <main>
          {selected ? (
            <EntityView id={selected} onSelect={select} />
          ) : (
            <HomeView onDataChanged={() => setRefreshKey((k) => k + 1)} />
          )}
        </main>
      </div>
    </div>
  )
}

export default App
