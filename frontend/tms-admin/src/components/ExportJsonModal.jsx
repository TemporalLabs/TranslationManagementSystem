import { useMemo, useState } from 'react'

function ExportJsonModal({ isOpen, languages, defaultLanguageCode, ...formProps }) {
  const normalizedDefault = (defaultLanguageCode || 'en').trim().toLowerCase()

  const exportOptions = useMemo(
    () =>
      languages
        .map((language) => language.trim().toLowerCase())
        .filter((language) => language && language !== normalizedDefault),
    [languages, normalizedDefault],
  )

  if (!isOpen) {
    return null
  }

  // Mounted only while open and keyed by its options, so the form starts fresh each time.
  return (
    <ExportJsonForm
      key={exportOptions.join('|')}
      exportOptions={exportOptions}
      normalizedDefault={normalizedDefault}
      {...formProps}
    />
  )
}

function ExportJsonForm({ exportOptions, normalizedDefault, onClose, onExport, isSubmitting }) {
  const [mode, setMode] = useState('complete')
  const [selectedLanguages, setSelectedLanguages] = useState(exportOptions)
  const [error, setError] = useState('')

  const selectableOptions =
    mode === 'complete' ? [normalizedDefault, ...exportOptions] : exportOptions

  function toggleLanguage(language) {
    setSelectedLanguages((current) =>
      current.includes(language)
        ? current.filter((item) => item !== language)
        : [...current, language],
    )
  }

  async function handleSubmit(event) {
    event.preventDefault()

    if (selectedLanguages.length === 0) {
      setError('Select at least one target language.')
      return
    }

    setError('')

    try {
      await onExport({ mode, languages: selectedLanguages })
      onClose()
    } catch (requestError) {
      setError(requestError?.message || 'Export failed. Please try again.')
    }
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true">
      <form className="modal" onSubmit={handleSubmit}>
        <h3>Export Flattened JSON</h3>
        <p className="status">
          Export per-language flattened JSON files for project translations. Base language:{' '}
          <strong>{normalizedDefault}</strong>
        </p>

        <div className="source-toggle" role="tablist" aria-label="Export mode">
          <button
            type="button"
            className={`secondary ${mode === 'complete' ? 'active-toggle' : ''}`}
            onClick={() => setMode('complete')}
            disabled={isSubmitting}
          >
            Complete JSON
          </button>
          <button
            type="button"
            className={`secondary ${mode === 'missing' ? 'active-toggle' : ''}`}
            onClick={() => {
              setMode('missing')
              setSelectedLanguages((current) =>
                current.filter((language) => language !== normalizedDefault),
              )
            }}
            disabled={isSubmitting}
          >
            Missing-only JSON
          </button>
        </div>

        {selectableOptions.length === 0 ? (
          <p className="empty-state">No exportable target languages available.</p>
        ) : (
          <>
            <div className="selection-actions">
              <button
                type="button"
                className="secondary"
                onClick={() => setSelectedLanguages(selectableOptions)}
                disabled={isSubmitting || selectedLanguages.length === selectableOptions.length}
              >
                Select all
              </button>
              <button
                type="button"
                className="secondary"
                onClick={() => setSelectedLanguages([])}
                disabled={isSubmitting || selectedLanguages.length === 0}
              >
                Select none
              </button>
            </div>

            <div className="language-checklist" role="group" aria-label="Export languages">
              {selectableOptions.map((language) => (
                <label key={language} className="checkbox-row">
                  <input
                    type="checkbox"
                    checked={selectedLanguages.includes(language)}
                    onChange={() => toggleLanguage(language)}
                    disabled={isSubmitting}
                  />
                  <span>{language}</span>
                </label>
              ))}
            </div>
          </>
        )}

        {error && <p className="error">{error}</p>}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" disabled={isSubmitting || selectableOptions.length === 0}>
            {isSubmitting ? 'Exporting...' : 'Export'}
          </button>
        </div>
      </form>
    </div>
  )
}

export default ExportJsonModal
