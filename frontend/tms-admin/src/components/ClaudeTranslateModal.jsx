import { useState } from 'react'
import api from '../api/client'
import { downloadJson, readJson } from '../utils/claudeFiles'

const MAX_LISTED = 200

function ClaudeTranslateModal({ projectId, languages, onClose, onChanged }) {
  const [language, setLanguage] = useState('')
  const [results, setResults] = useState(null)
  const [preview, setPreview] = useState(null)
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

  const exportFile = () =>
    run(async () => {
      const { data } = await api.post('/translations/claude-translate/export', language ? [language] : languages, {
        params: { projectId },
      })
      const filled = data.filled > 0 ? `Filled ${data.filled} repeated text(s) without Claude. ` : ''

      if (data.pack) {
        downloadJson('tms-translate.json', data.pack)
        setMessage(`${filled}Downloaded ${data.pack.items.length} text(s) to translate.`)
      } else {
        setMessage(`${filled}Nothing is left to translate.`)
      }

      if (data.filled > 0) {
        await onChanged()
      }
    })

  const send = (body, apply) =>
    api.post('/translations/claude-translate/results', body, { params: { projectId, apply } })

  const save = () =>
    run(async () => {
      const { data } = await send(results, true)
      await onChanged(`Saved ${data.accepted} translation(s) from Claude.`)
      onClose()
    })

  // Problems first: they are what the reader has to look at.
  const listed = preview ? [...preview.items].sort((a, b) => Number(!a.problem) - Number(!b.problem)).slice(0, MAX_LISTED) : []

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Translate with Claude">
      <div className="modal modal-large">
        <h3>Translate with Claude</h3>

        <p>
          <strong>1. Export</strong> the missing and outdated texts. Repeated texts are filled in at once.
        </p>
        <div className="filter-row">
          <label>
            Language
            <select value={language} onChange={(event) => setLanguage(event.target.value)}>
              <option value="">All languages</option>
              {languages.map((code) => (
                <option key={code} value={code}>
                  {code}
                </option>
              ))}
            </select>
          </label>
          <button type="button" onClick={exportFile} disabled={busy || languages.length === 0}>
            Export for Claude
          </button>
        </div>

        <p>
          <strong>2. Translate:</strong> open this project in Claude Code and run <code>/translate-missing</code>. It takes
          the newest export from your Downloads folder and saves <code>tms-translated-….json</code> next to it.
        </p>

        <label>
          <strong>3. Import Claude&apos;s translations</strong>
          <input
            type="file"
            accept=".json,application/json"
            onChange={(event) => {
              const [file] = event.target.files
              setPreview(null)
              setResults(null)
              if (file) {
                void run(async () => {
                  const body = await readJson(file)
                  setPreview((await send(body, false)).data)
                  setResults(body)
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
              {preview.accepted} to save ({preview.kept} stay in the source language), {preview.rejected} rejected,{' '}
              {preview.stale} skipped because the text changed or was filled after the export.
              {preview.items.length > MAX_LISTED && ` The first ${MAX_LISTED} are listed.`}
            </p>
            <ul className="change-list">
              {listed.map((item) => (
                <li key={`${item.language}:${item.key}`}>
                  <div>
                    <strong>{item.problem ? 'Rejected' : item.language}</strong>{' '}
                    <span className="change-time">{item.problem ? `${item.language} · ${item.key}` : item.key}</span>
                    <p>
                      {item.source} → {item.text}
                    </p>
                    {item.problem && <p className="change-time">{item.problem}</p>}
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
            <button type="button" onClick={save} disabled={busy || preview.accepted === 0}>
              Save {preview.accepted} translation(s)
            </button>
          )}
        </div>
      </div>
    </div>
  )
}

export default ClaudeTranslateModal
