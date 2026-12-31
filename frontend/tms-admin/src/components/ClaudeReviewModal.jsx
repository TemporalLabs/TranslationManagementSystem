import { useState } from 'react'
import api from '../api/client'
import { downloadJson, readJson } from '../utils/claudeFiles'

const ACTIONS = {
  replace: 'Replace',
  suggest: 'Suggest only',
  flag: 'Flag',
  rejected: 'Rejected',
}

/** Reads the answer files and joins them. */
async function readResults(files) {
  const parts = await Promise.all(Array.from(files).map(readJson))

  if (parts.some((part) => part.language !== parts[0].language || part.projectId !== parts[0].projectId)) {
    throw new Error('Import one language of one project at a time.')
  }

  return { ...parts[0], results: parts.flatMap((part) => part.results ?? []) }
}

function ClaudeReviewModal({ projectId, languages, onClose, onApplied }) {
  const [language, setLanguage] = useState(languages.includes('hi') ? 'hi' : (languages[0] ?? ''))
  const [scope, setScope] = useState('changed')
  const [results, setResults] = useState(null)
  const [preview, setPreview] = useState(null)
  const [replaceUnknown, setReplaceUnknown] = useState(false)
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function run(action) {
    setBusy(true)
    setError('')
    setMessage('')

    try {
      await action()
    } catch (requestError) {
      setError(requestError?.response?.data?.message || requestError?.message || 'That did not work.')
    } finally {
      setBusy(false)
    }
  }

  const exportFiles = () =>
    run(async () => {
      const response = await api.get('/translations/review/packs', { params: { projectId, language, scope } })
      const packs = response.data ?? []
      packs.forEach((pack) => downloadJson(`tms-review-${language}-${pack.part}-of-${pack.parts}.json`, pack))
      setMessage(packs.length === 0 ? 'Nothing to check in this language.' : `Downloaded ${packs.length} file(s).`)
    })

  const send = (body, apply, includeUnknown) =>
    api.post('/translations/review/results', body, {
      params: { projectId, apply, replaceUnknown: includeUnknown },
    })

  const loadPreview = (body, includeUnknown) =>
    run(async () => {
      setPreview((await send(body, false, includeUnknown)).data)
    })

  const apply = () =>
    run(async () => {
      const response = await send(results, true, replaceUnknown)
      await onApplied(response.data)
      onClose()
    })

  const count = (action) => preview.items.filter((item) => item.action === action).length

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Claude review">
      <div className="modal modal-large">
        <h3>Claude review</h3>

        <p>
          <strong>1. Export.</strong> Then check the files with your own Claude Pro: run{' '}
          <code>/review-translations</code> in Claude Code, or upload one file at a time to claude.ai.
        </p>
        <div className="filter-row">
          <label>
            Language
            <select value={language} onChange={(event) => setLanguage(event.target.value)}>
              {languages.map((code) => (
                <option key={code} value={code}>
                  {code}
                </option>
              ))}
            </select>
          </label>
          <label>
            Texts
            <select value={scope} onChange={(event) => setScope(event.target.value)}>
              <option value="changed">Not checked yet</option>
              <option value="flagged">Needs attention</option>
              <option value="all">All</option>
            </select>
          </label>
          <button type="button" onClick={exportFiles} disabled={busy || !language}>
            Export for Claude
          </button>
        </div>

        <label>
          <strong>2. Import Claude&apos;s answers</strong> (you can choose several files)
          <input
            type="file"
            accept=".json,application/json"
            multiple
            onChange={(event) => {
              const { files } = event.target
              setPreview(null)
              setResults(null)
              if (files.length > 0) {
                void run(async () => {
                  const body = await readResults(files)
                  setResults(body)
                  setPreview((await send(body, false, replaceUnknown)).data)
                })
              }
            }}
          />
        </label>

        {message && <p className="status">{message}</p>}
        {error && <p className="error">{error}</p>}

        {preview && (
          <>
            <p className="status">
              {results.language}: {preview.approved} approved, {count('replace')} to replace, {count('suggest')} suggested,{' '}
              {count('flag')} flagged, {count('rejected')} rejected, {preview.stale} skipped because the text changed after
              the export.
            </p>
            <label className="checkbox-row">
              <input
                type="checkbox"
                checked={replaceUnknown}
                disabled={busy}
                onChange={(event) => {
                  setReplaceUnknown(event.target.checked)
                  void loadPreview(results, event.target.checked)
                }}
              />
              <span>Also replace texts whose author is unknown. Texts edited by a person are never replaced.</span>
            </label>
            <ul className="change-list">
              {preview.items.map((item) => (
                <li key={item.key}>
                  <div>
                    <strong>{ACTIONS[item.action]}</strong> <span className="change-time">{item.key}</span>
                    <p>{item.source}</p>
                    <p>
                      {item.newText ? <del>{item.current}</del> : item.current}
                      {item.newText && ` → ${item.newText}`}
                    </p>
                    {item.reason && <p className="change-time">{item.reason}</p>}
                  </div>
                </li>
              ))}
            </ul>
          </>
        )}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
          {preview && (
            <button type="button" onClick={apply} disabled={busy}>
              Apply
            </button>
          )}
        </div>
      </div>
    </div>
  )
}

export default ClaudeReviewModal
