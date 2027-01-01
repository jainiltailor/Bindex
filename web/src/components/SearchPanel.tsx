import { useEffect, useState } from 'react'
import { api, entityTypes, type Entity, type EntityType } from '../api/client'
import { TypeBadge } from './TypeBadge'

type Props = {
  selectedId: string | null
  onSelect: (id: string) => void
  refreshKey: number
}

export function SearchPanel({ selectedId, onSelect, refreshKey }: Props) {
  const [text, setText] = useState('')
  const [type, setType] = useState<EntityType | ''>('')
  const [results, setResults] = useState<Entity[]>([])
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const timer = window.setTimeout(() => {
      api
        .search(text, type || undefined)
        .then((found) => {
          setResults(found)
          setError(null)
        })
        .catch((e: unknown) => setError(e instanceof Error ? e.message : 'Search failed'))
    }, 200)
    return () => window.clearTimeout(timer)
  }, [text, type, refreshKey])

  return (
    <aside className="search-panel" aria-label="Search">
      <input
        className="search-input"
        type="search"
        placeholder="Search people, devices, apps…"
        value={text}
        onChange={(e) => setText(e.target.value)}
        aria-label="Search entities"
      />
      <div className="type-filter" role="group" aria-label="Filter by type">
        <button className={type === '' ? 'chip active' : 'chip'} aria-pressed={type === ''} onClick={() => setType('')}>
          All
        </button>
        {entityTypes.map((t) => (
          <button key={t} className={type === t ? 'chip active' : 'chip'} aria-pressed={type === t} onClick={() => setType(t)}>
            {t}
          </button>
        ))}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <p className="visually-hidden" role="status">
        {error ? '' : `${results.length} ${results.length === 1 ? 'result' : 'results'}`}
      </p>
      <ul className="results" aria-label="Search results">
        {results.map((entity) => (
          <li key={entity.id}>
            <button
              className={entity.id === selectedId ? 'result selected' : 'result'}
              aria-current={entity.id === selectedId ? 'true' : undefined}
              onClick={() => onSelect(entity.id)}
            >
              <TypeBadge type={entity.type} />
              <span className="result-name">{entity.displayName}</span>
              {entity.status && <span className="result-status">{entity.status}</span>}
            </button>
          </li>
        ))}
        {results.length === 0 && !error && <li className="muted">No matches.</li>}
      </ul>
    </aside>
  )
}
