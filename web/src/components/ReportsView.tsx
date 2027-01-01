import { useEffect, useState } from 'react'
import { api, type ReportData, type ReportDefinition } from '../api/client'
import { formatDateTime } from '../lib/format'

const previewRows = 50

export function ReportsView() {
  const [definitions, setDefinitions] = useState<ReportDefinition[]>([])
  const [preview, setPreview] = useState<ReportData | null>(null)
  const [loading, setLoading] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    api
      .reports()
      .then(setDefinitions)
      .catch((e: unknown) => setError(e instanceof Error ? e.message : 'Failed to load'))
  }, [])

  async function show(name: string) {
    setLoading(name)
    setError(null)
    try {
      setPreview(await api.report(name))
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to run the report')
    } finally {
      setLoading(null)
    }
  }

  return (
    <section>
      <div className="card">
        <h2>Reports</h2>
        <p className="muted">Each report reflects the graph as it stands now. Download it as CSV for a spreadsheet, or preview it here.</p>
        {error && <p className="error" role="alert">{error}</p>}
        <table className="grants">
          <tbody>
            {definitions.map((d) => (
              <tr key={d.name}>
                <td>
                  <strong>{d.title}</strong>
                  <div className="muted">{d.description}</div>
                </td>
                <td className="actions">
                  <button onClick={() => show(d.name)} disabled={loading === d.name}>
                    {loading === d.name ? 'Running…' : 'Preview'}
                  </button>{' '}
                  <a className="button" href={api.reportCsvUrl(d.name)}>
                    Download CSV
                  </a>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {preview && (
        <div className="card">
          <div className="card-head">
            <h3>{preview.title}</h3>
            <span className="muted">
              {preview.rows.length} row(s) · generated {formatDateTime(preview.generatedAt)}
            </span>
          </div>
          {preview.rows.length > previewRows && <p className="muted">Showing the first {previewRows}. Download the CSV for all rows.</p>}
          <div className="table-scroll">
            <table className="grants">
              <thead>
                <tr>
                  {preview.columns.map((c) => (
                    <th scope="col" key={c}>{c.replace(/_/g, ' ')}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {preview.rows.slice(0, previewRows).map((row, i) => (
                  <tr key={i}>
                    {preview.columns.map((c) => (
                      <td key={c}>{row[c]}</td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </section>
  )
}
