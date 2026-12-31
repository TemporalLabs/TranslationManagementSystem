import { useEffect, useState } from 'react'
import api from '../api/client'

function GlossaryModal({ projectId, languages, onClose }) {
  const [terms, setTerms] = useState(null)
  const [version, setVersion] = useState(0)
  const [term, setTerm] = useState('')
  const [languageCode, setLanguageCode] = useState('')
  const [translation, setTranslation] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    let isCancelled = false

    api
      .get(`/projects/${projectId}/glossary`)
      .then((response) => {
        if (!isCancelled) {
          setTerms(response.data ?? [])
        }
      })
      .catch(() => {
        if (!isCancelled) {
          setError('Failed to load the glossary.')
        }
      })

    return () => {
      isCancelled = true
    }
  }, [projectId, version])

  async function run(action) {
    setError('')

    try {
      await action()
      setVersion((current) => current + 1)
    } catch {
      setError('That did not work. Please try again.')
    }
  }

  function handleSubmit(event) {
    event.preventDefault()
    void run(async () => {
      await api.put(`/projects/${projectId}/glossary`, { term, languageCode, translation })
      setTerm('')
      setTranslation('')
    })
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Glossary">
      <form className="modal modal-wide" onSubmit={handleSubmit}>
        <h3>Glossary</h3>
        <p>
          Gemini and Claude receive these terms with every text that contains them. Leave the translation empty for names
          that must never be translated.
        </p>

        <div className="filter-row">
          <label>
            Term
            <input value={term} maxLength={200} required onChange={(event) => setTerm(event.target.value)} />
          </label>
          <label>
            Language
            <select value={languageCode} onChange={(event) => setLanguageCode(event.target.value)}>
              <option value="">All</option>
              {languages.map((code) => (
                <option key={code} value={code}>
                  {code}
                </option>
              ))}
            </select>
          </label>
          <label>
            Translation
            <input
              value={translation}
              maxLength={200}
              placeholder="Keep as it is"
              onChange={(event) => setTranslation(event.target.value)}
            />
          </label>
          <button type="submit" disabled={!term.trim()}>
            Save term
          </button>
        </div>

        {error && <p className="error">{error}</p>}
        {!terms && !error && <p className="status">Loading...</p>}
        {terms?.length === 0 && <p className="empty-state">No terms yet.</p>}

        <ul className="change-list">
          {terms?.map((item) => (
            <li key={item.id}>
              <span>
                <strong>{item.term}</strong> ({item.languageCode || 'all'}): {item.translation || 'keep as it is'}
              </span>
              <button
                type="button"
                className="danger small"
                aria-label={`Delete ${item.term}`}
                onClick={() => run(() => api.delete(`/projects/${projectId}/glossary/${item.id}`))}
              >
                Delete
              </button>
            </li>
          ))}
        </ul>

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
        </div>
      </form>
    </div>
  )
}

export default GlossaryModal
