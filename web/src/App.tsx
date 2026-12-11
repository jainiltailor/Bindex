import { useEffect, useState } from 'react'

type ApiInfo = {
  name: string
  version: string
  environment: string
}

type ApiState =
  | { kind: 'loading' }
  | { kind: 'ok'; info: ApiInfo }
  | { kind: 'error'; message: string }

function App() {
  const [api, setApi] = useState<ApiState>({ kind: 'loading' })

  useEffect(() => {
    const controller = new AbortController()

    fetch('/api/info', { signal: controller.signal })
      .then(async (response) => {
        if (!response.ok) {
          throw new Error(`API answered ${response.status}`)
        }
        const info = (await response.json()) as ApiInfo
        setApi({ kind: 'ok', info })
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted) return
        const message = error instanceof Error ? error.message : 'Unknown error'
        setApi({ kind: 'error', message })
      })

    return () => controller.abort()
  }, [])

  return (
    <main className="shell">
      <h1>Bindex</h1>
      <p className="tagline">See who has what, on which device, and why.</p>

      <section className="card" aria-live="polite">
        {api.kind === 'loading' && <p>Connecting to the API…</p>}
        {api.kind === 'ok' && (
          <p>
            API status: <span className="status ok">online</span> · {api.info.name}{' '}
            {api.info.version} ({api.info.environment})
          </p>
        )}
        {api.kind === 'error' && (
          <p>
            API status: <span className="status bad">unreachable</span> · {api.message}
          </p>
        )}
      </section>
    </main>
  )
}

export default App
