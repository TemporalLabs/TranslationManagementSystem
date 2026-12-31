import { useEffect, useState } from 'react'
import api from '../api/client'

const ISSUES = {
  review: 'Doubted by Claude',
  outdated: 'Source text changed',
  placeholder: 'Broken placeholder',
  untranslated: 'Not translated',
  glossary: 'Glossary term changed',
  inconsistent: 'Inconsistent wording',
  waiting: 'Waiting for a new translation',
}

const cellId = (item) => `${item.key}|${item.languageCode}`

function NeedsAttentionModal({ projectId, languages, onClose, onSave, onRetranslate }) {
  const [language, setLanguage] = useState('')
  const [issue, setIssue] = useState('')
  const [report, setReport] = useState(null)
  const [version, setVersion] = useState(0)
  const [drafts, setDrafts] = useState({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    let isCancelled = false

    api
      .get('/translations/quality', {
        params: { projectId, language: language || undefined, issue: issue || undefined },
      })
      .then((response) => {
        if (!isCancelled) {
          setReport(response.data)
        }
      })
      .catch(() => {
        if (!isCancelled) {
          setError('Failed to load the list.')
        }
      })

    return () => {
      isCancelled = true
    }
  }, [projectId, language, issue, version])

  async function run(action) {
    setBusy(true)
    setError('')

    try {
      await action()
      setVersion((current) => current + 1)
    } catch {
      setError('That did not work. Please try again.')
    } finally {
      setBusy(false)
    }
  }

  const post = (path, items) =>
    api.post(`/translations/quality/${path}`, {
      projectId,
      cells: items.map(({ key, languageCode }) => ({ key, languageCode })),
    })

  const accept = (items) => run(() => post('accept', items))

  const retranslate = (items) =>
    run(async () => {
      await post('retranslate', items)
      await onRetranslate(items)
    })

  const save = (item, value) =>
    run(async () => {
      await onSave(item.key, item.languageCode, value)
      await post('accept', [item])
      setDrafts((current) => ({ ...current, [cellId(item)]: undefined }))
    })

  const items = report?.items ?? []

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Needs attention">
      <div className="modal modal-large">
        <h3>Needs attention{report ? ` (${report.total})` : ''}</h3>

        <div className="filter-row">
          <label>
            Language
            <select value={language} onChange={(event) => setLanguage(event.target.value)}>
              <option value="">All</option>
              {languages.map((code) => (
                <option key={code} value={code}>
                  {code}
                </option>
              ))}
            </select>
          </label>
          <label>
            Problem
            <select value={issue} onChange={(event) => setIssue(event.target.value)}>
              <option value="">All</option>
              {Object.entries(ISSUES).map(([code, label]) => (
                <option key={code} value={code}>
                  {label} ({report?.counts?.[code] ?? 0})
                </option>
              ))}
            </select>
          </label>
        </div>

        {error && <p className="error">{error}</p>}
        {!report && !error && <p className="status">Loading...</p>}
        {report && items.length === 0 && <p className="empty-state">Nothing needs attention.</p>}

        <ul className="change-list">
          {items.map((item) => {
            const draft = drafts[cellId(item)] ?? item.value

            return (
              <li key={cellId(item)} className="attention-item">
                <div>
                  <strong>{ISSUES[item.issue] ?? item.issue}</strong>{' '}
                  <span className="change-time">
                    {item.key} ({item.languageCode})
                  </span>
                  <p>{item.source}</p>
                  <textarea
                    aria-label={`Translation of ${item.key} (${item.languageCode})`}
                    value={draft}
                    rows={2}
                    onChange={(event) =>
                      setDrafts((current) => ({ ...current, [cellId(item)]: event.target.value }))
                    }
                  />
                  {item.note && <p className="change-time">{item.note}</p>}
                  {item.suggestion && (
                    <p>
                      Suggestion: {item.suggestion}{' '}
                      <button
                        type="button"
                        className="secondary small"
                        disabled={busy}
                        onClick={() => save(item, item.suggestion)}
                      >
                        Use it
                      </button>
                    </p>
                  )}
                </div>
                <div className="attention-actions">
                  {draft.trim() && draft !== item.value ? (
                    <button type="button" disabled={busy} onClick={() => save(item, draft)}>
                      Save
                    </button>
                  ) : (
                    <button type="button" className="secondary" disabled={busy} onClick={() => accept([item])}>
                      Looks fine
                    </button>
                  )}
                  <button type="button" className="secondary" disabled={busy} onClick={() => retranslate([item])}>
                    Re-translate
                  </button>
                </div>
              </li>
            )
          })}
        </ul>

        {report && report.total > items.length && (
          <p className="status">
            Showing the first {items.length} of {report.total}.
          </p>
        )}

        <div className="modal-actions">
          {items.length > 1 && (
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() => {
                if (window.confirm(`Re-translate all ${items.length} texts in this list?`)) {
                  void retranslate(items)
                }
              }}
            >
              Re-translate all shown
            </button>
          )}
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
        </div>
      </div>
    </div>
  )
}

export default NeedsAttentionModal
