import { useEffect, useState } from 'react'

function ImportLanguageModal({ isOpen, languages, defaultLanguageCode, onClose, onImport }) {
  const [selectedLanguage, setSelectedLanguage] = useState(defaultLanguageCode || '')
  const [sourceType, setSourceType] = useState('file')
  const [file, setFile] = useState(null)
  const [jsonText, setJsonText] = useState('')
  const [previewCount, setPreviewCount] = useState(0)
  const [isSubmitting, setIsSubmitting] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    if (!isOpen) {
      return
    }

    const fallbackLanguage = languages.includes(defaultLanguageCode)
      ? defaultLanguageCode
      : languages[0] || ''

    setSelectedLanguage(fallbackLanguage)
    setSourceType('file')
    setFile(null)
    setJsonText('')
    setPreviewCount(0)
    setError('')
  }, [isOpen, languages, defaultLanguageCode])

  if (!isOpen) {
    return null
  }

  function parseFlattenedJson(rawText) {
    let parsed

    try {
      parsed = JSON.parse(rawText)
    } catch {
      throw new Error('Invalid JSON. Please paste a valid flattened JSON object.')
    }

    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
      throw new Error('JSON must be an object with key-value pairs.')
    }

    const entries = Object.entries(parsed)
    if (entries.length === 0) {
      throw new Error('JSON object is empty.')
    }

    const hasInvalidValue = entries.some(([, value]) => typeof value === 'object' && value !== null)
    if (hasInvalidValue) {
      throw new Error('Flattened JSON only supports primitive values (string, number, boolean, null).')
    }

    return parsed
  }

  async function handleSubmit(event) {
    event.preventDefault()

    if (!selectedLanguage) {
      setError('Please select a language.')
      return
    }

    let payloadFile = file

    if (sourceType === 'file') {
      if (!file) {
        setError('Please select a flattened JSON file.')
        return
      }
    } else {
      if (!jsonText.trim()) {
        setError('Please paste flattened JSON content.')
        return
      }

      const parsed = parseFlattenedJson(jsonText)
      const normalizedText = `${JSON.stringify(parsed, null, 2)}\n`
      payloadFile = new File([normalizedText], `pasted-${selectedLanguage || 'lang'}.flat.json`, {
        type: 'application/json',
      })
    }

    setError('')
    setIsSubmitting(true)

    try {
      await onImport({ languageCode: selectedLanguage, file: payloadFile })
      onClose()
    } catch (importError) {
      setError(importError?.message || 'Import failed. Please try again.')
    } finally {
      setIsSubmitting(false)
    }
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true">
      <form className="modal" onSubmit={handleSubmit}>
        <h3>Import Flattened JSON</h3>

        <div className="source-toggle" role="tablist" aria-label="Import source">
          <button
            type="button"
            className={`secondary ${sourceType === 'file' ? 'active-toggle' : ''}`}
            onClick={() => {
              setSourceType('file')
              setError('')
            }}
          >
            Upload file
          </button>
          <button
            type="button"
            className={`secondary ${sourceType === 'text' ? 'active-toggle' : ''}`}
            onClick={() => {
              setSourceType('text')
              setError('')
            }}
          >
            Paste JSON
          </button>
        </div>

        <label>
          Language
          <select
            value={selectedLanguage}
            onChange={(event) => setSelectedLanguage(event.target.value)}
          >
            {languages.map((language) => (
              <option key={language} value={language}>
                {language}
              </option>
            ))}
          </select>
        </label>

        {sourceType === 'file' ? (
          <label>
            Flattened JSON file
            <input
              type="file"
              accept=".json,application/json"
              onChange={(event) => {
                const nextFile = event.target.files?.[0] || null
                setFile(nextFile)
                setPreviewCount(0)
              }}
            />
          </label>
        ) : (
          <label>
            Flattened JSON content
            <textarea
              className="json-textarea"
              placeholder={'{\n  "auth.login.title": "Sign in",\n  "auth.login.subtitle": "Welcome"\n}'}
              value={jsonText}
              onChange={(event) => {
                const next = event.target.value
                setJsonText(next)

                try {
                  const parsed = parseFlattenedJson(next)
                  setPreviewCount(Object.keys(parsed).length)
                } catch {
                  setPreviewCount(0)
                }
              }}
            />
          </label>
        )}

        {sourceType === 'text' && previewCount > 0 && (
          <p className="status">Detected {previewCount} key(s) in pasted JSON.</p>
        )}

        {error && <p className="error">{error}</p>}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" disabled={isSubmitting}>
            {isSubmitting ? 'Importing...' : 'Import'}
          </button>
        </div>
      </form>
    </div>
  )
}

export default ImportLanguageModal
