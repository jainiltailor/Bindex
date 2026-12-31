import { useEffect, useMemo, useState } from 'react'
import {
  api,
  objectName,
  type ColumnChoice,
  type EntityRuleInput,
  type EntityTypeSuggestion,
  type MappingPreview,
  type MappingSuggestions,
  type Source,
} from '../api/client'

type Props = {
  source: Source
  onSaved: () => void
  onClose: () => void
}

/** What the person has chosen for one source object: an entity type and the columns for each role. */
type ObjectChoice = {
  object: string
  include: boolean
  suggestionIndex: number
  key: string
  matches: ColumnChoice[]
  displayName: string
  status: string
  attributes: (ColumnChoice & { include: boolean })[]
}

type Step = 'choose' | 'review'

const percent = (value: number) => `${Math.round(value * 100)}%`

function choiceFrom(object: string, suggestion: EntityTypeSuggestion | undefined, include: boolean): ObjectChoice {
  return {
    object,
    include: include && suggestion !== undefined,
    suggestionIndex: 0,
    key: suggestion?.key.expression ?? '',
    matches: suggestion?.matchKeys ?? [],
    displayName: suggestion?.displayName?.expression ?? '',
    status: suggestion?.status?.expression ?? '',
    attributes: (suggestion?.attributes ?? []).map((a) => ({ ...a, include: true })),
  }
}

/**
 * Guided mapping: Bindex profiles the source, suggests what each object holds, and the person confirms
 * or adjusts the suggestion, previews real rows and saves. The YAML stays visible as an advanced option.
 */
export function MappingWizard({ source, onSaved, onClose }: Props) {
  const [suggestions, setSuggestions] = useState<MappingSuggestions | null>(null)
  const [choices, setChoices] = useState<ObjectChoice[]>([])
  const [step, setStep] = useState<Step>('choose')
  const [yaml, setYaml] = useState('')
  const [preview, setPreview] = useState<MappingPreview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(true)
  const [advanced, setAdvanced] = useState(false)

  useEffect(() => {
    let cancelled = false
    api
      .suggestMapping(source.id)
      .then((result) => {
        if (cancelled) return
        setSuggestions(result)
        setChoices(
          result.objects.map((o) => choiceFrom(objectName(o.sourceObject), o.suggestions[0], (o.suggestions[0]?.confidence ?? 0) >= 0.5)),
        )
      })
      .catch((e: unknown) => !cancelled && setError(e instanceof Error ? e.message : 'Could not profile the source'))
      .finally(() => !cancelled && setBusy(false))
    return () => {
      cancelled = true
    }
  }, [source.id])

  const included = useMemo(() => choices.filter((c) => c.include && c.key.trim() !== ''), [choices])

  function update(index: number, change: Partial<ObjectChoice>) {
    setChoices((all) => all.map((c, i) => (i === index ? { ...c, ...change } : c)))
  }

  function pickType(index: number, suggestionIndex: number) {
    const object = suggestions?.objects[index]
    if (!object) return
    setChoices((all) =>
      all.map((c, i) =>
        i === index ? { ...choiceFrom(c.object, object.suggestions[suggestionIndex], true), suggestionIndex } : c,
      ),
    )
  }

  function rules(): EntityRuleInput[] {
    return included.map((c) => {
      const suggestion = suggestions?.objects.find((o) => objectName(o.sourceObject) === c.object)?.suggestions[c.suggestionIndex]
      return {
        type: suggestion?.type ?? 'User',
        from: c.object,
        key: c.key.trim(),
        match: Object.fromEntries(c.matches.filter((m) => m.expression.trim()).map((m) => [m.role, m.expression.trim()])),
        displayName: c.displayName.trim() || undefined,
        status: c.status.trim() || undefined,
        attributes: Object.fromEntries(c.attributes.filter((a) => a.include).map((a) => [a.role, a.expression])),
      }
    })
  }

  async function review() {
    setBusy(true)
    setError(null)
    try {
      const draft = await api.draftMapping(source.name, rules())
      setYaml(draft.yaml)
      setPreview(await api.previewMapping(source.id, draft.yaml))
      setStep('review')
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not build the mapping')
    } finally {
      setBusy(false)
    }
  }

  async function refreshPreview() {
    setBusy(true)
    setError(null)
    try {
      setPreview(await api.previewMapping(source.id, yaml))
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not preview')
    } finally {
      setBusy(false)
    }
  }

  async function save() {
    setBusy(true)
    setError(null)
    try {
      await api.updateSource(source.id, {
        name: source.name,
        kind: source.kind,
        connectionRef: source.connectionRef ?? undefined,
        settings: source.settings,
        mappingYaml: yaml,
        scheduleMinutes: source.scheduleMinutes,
        enabled: source.enabled,
      })
      onSaved()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not save the mapping')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="card wizard" role="region" aria-label={`Mapping wizard for ${source.name}`}>
      <div className="card-head">
        <h3>Map {source.name}</h3>
        <div className="actions inline">
          <button type="button" onClick={onClose}>
            Close
          </button>
        </div>
      </div>
      <ol className="wizard-steps" aria-label="Steps">
        <li aria-current={step === 'choose' ? 'step' : undefined}>1. Choose what each table holds</li>
        <li aria-current={step === 'review' ? 'step' : undefined}>2. Preview and save</li>
      </ol>

      {busy && !suggestions && <p className="muted">Profiling {source.name}… reading up to 1,000 rows per table.</p>}
      {error && (
        <p className="error pre" role="alert">
          {error}
        </p>
      )}

      {step === 'choose' && suggestions && (
        <>
          {suggestions.objects.length === 0 && <p className="muted">No tables or objects were found in this source.</p>}
          {suggestions.objects.map((o, index) => {
            const choice = choices[index]
            if (!choice) return null
            const current = o.suggestions[choice.suggestionIndex]
            return (
              <fieldset key={choice.object} className="wizard-object">
                <legend>
                  <label className="inline-check">
                    <input
                      type="checkbox"
                      checked={choice.include}
                      disabled={o.suggestions.length === 0}
                      onChange={(e) => update(index, { include: e.target.checked })}
                    />
                    <strong className="mono">{choice.object}</strong>
                  </label>
                  <span className="muted small"> · {o.rowsProfiled} rows profiled</span>
                </legend>
                {o.suggestions.length === 0 ? (
                  <p className="muted small">No users, devices, applications or groups recognised here. Map it in YAML if it matters.</p>
                ) : (
                  <>
                    <label>
                      Holds
                      <select value={choice.suggestionIndex} onChange={(e) => pickType(index, Number(e.target.value))}>
                        {o.suggestions.map((s, i) => (
                          <option key={s.type} value={i}>
                            {s.type} ({percent(s.confidence)} sure)
                          </option>
                        ))}
                      </select>
                    </label>
                    {current && (
                      <ul className="plain small muted">
                        {current.reasons.map((r) => (
                          <li key={r}>{r}</li>
                        ))}
                      </ul>
                    )}
                    {choice.include && (
                      <div className="wizard-grid">
                        <label>
                          Key <span className="muted small">(identifies one {current?.type.toLowerCase()})</span>
                          <input className="mono" value={choice.key} onChange={(e) => update(index, { key: e.target.value })} required />
                        </label>
                        {choice.matches.map((m, mi) => (
                          <label key={m.role}>
                            Match key: {m.role}
                            <input
                              className="mono"
                              value={m.expression}
                              onChange={(e) =>
                                update(index, {
                                  matches: choice.matches.map((x, xi) => (xi === mi ? { ...x, expression: e.target.value } : x)),
                                })
                              }
                            />
                          </label>
                        ))}
                        <label>
                          Display name
                          <input className="mono" value={choice.displayName} onChange={(e) => update(index, { displayName: e.target.value })} />
                        </label>
                        <label>
                          Status
                          <input className="mono" value={choice.status} onChange={(e) => update(index, { status: e.target.value })} />
                        </label>
                        {choice.attributes.length > 0 && (
                          <div className="wide">
                            <span>Attributes to keep</span>
                            <div className="checks">
                              {choice.attributes.map((a, ai) => (
                                <label key={a.role} className="inline-check">
                                  <input
                                    type="checkbox"
                                    checked={a.include}
                                    onChange={(e) =>
                                      update(index, {
                                        attributes: choice.attributes.map((x, xi) => (xi === ai ? { ...x, include: e.target.checked } : x)),
                                      })
                                    }
                                  />
                                  <span className="mono">{a.column}</span>
                                </label>
                              ))}
                            </div>
                          </div>
                        )}
                      </div>
                    )}
                  </>
                )}
              </fieldset>
            )
          })}
          <div className="actions">
            <button type="button" disabled={busy || included.length === 0} onClick={() => void review()}>
              {busy ? 'Building…' : `Preview ${included.length} table(s)`}
            </button>
          </div>
        </>
      )}

      {step === 'review' && (
        <>
          {preview && preview.errors.length > 0 && (
            <div className="error" role="alert">
              <p>The mapping has problems:</p>
              <ul className="plain">
                {preview.errors.map((e) => (
                  <li key={`${e.path}:${e.message}`}>
                    <span className="mono">{e.path}</span>: {e.message}
                  </li>
                ))}
              </ul>
            </div>
          )}
          {preview && preview.errors.length === 0 && (
            <>
              <p>
                From the first {preview.rowsRead} rows: <strong>{preview.entities.length}</strong> entities,{' '}
                {preview.relationships} relationships, {preview.grants} grants
                {preview.issues.length > 0 && <>, {preview.issues.length} rows with issues</>}.
              </p>
              <div className="table-scroll">
                <table>
                  <caption className="visually-hidden">Preview of entities this mapping creates</caption>
                  <thead>
                    <tr>
                      <th scope="col">Type</th>
                      <th scope="col">Key</th>
                      <th scope="col">Display name</th>
                      <th scope="col">Match keys</th>
                      <th scope="col">Status</th>
                    </tr>
                  </thead>
                  <tbody>
                    {preview.entities.map((e) => (
                      <tr key={`${e.sourceObject}:${e.rowKey}:${e.type}`}>
                        <td>{e.type}</td>
                        <td className="mono">{e.key}</td>
                        <td>{e.displayName}</td>
                        <td className="mono small">
                          {Object.entries(e.matchKeys)
                            .map(([k, v]) => `${k}=${v}`)
                            .join(', ')}
                        </td>
                        <td>{e.status ?? ''}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              {preview.issues.length > 0 && (
                <ul className="plain small muted">
                  {preview.issues.slice(0, 10).map((i) => (
                    <li key={`${i.sourceObject}:${i.rowKey}:${i.rulePath}`}>
                      {i.sourceObject} row {i.rowKey}: {i.message}
                    </li>
                  ))}
                </ul>
              )}
            </>
          )}

          <details open={advanced} onToggle={(e) => setAdvanced((e.target as HTMLDetailsElement).open)}>
            <summary>Advanced: edit the mapping YAML</summary>
            <label className="visually-hidden" htmlFor="wizard-yaml">
              Mapping YAML
            </label>
            <textarea id="wizard-yaml" rows={16} value={yaml} onChange={(e) => setYaml(e.target.value)} spellCheck={false} className="mono" />
            <div className="actions">
              <button type="button" disabled={busy} onClick={() => void refreshPreview()}>
                Preview again
              </button>
            </div>
          </details>

          <div className="actions">
            <button type="button" disabled={busy} onClick={() => setStep('choose')}>
              Back
            </button>
            <button type="button" disabled={busy || !preview || preview.errors.length > 0} onClick={() => void save()}>
              {busy ? 'Saving…' : 'Save mapping'}
            </button>
          </div>
          <p className="muted small">Saving replaces this source's mapping. The next sync reads the source with it.</p>
        </>
      )}
    </div>
  )
}
