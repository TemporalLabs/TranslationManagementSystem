import { useMemo, useState } from 'react'

function AutoFillMissingModal({ isOpen, languages, defaultLanguageCode, ...formProps }) {
  const normalizedDefault = (defaultLanguageCode || 'en').trim().toLowerCase()

  const targetOptions = useMemo(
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
    <AutoFillMissingForm
      key={targetOptions.join('|')}
      targetOptions={targetOptions}
      normalizedDefault={normalizedDefault}
      {...formProps}
    />
  )
}

function AutoFillMissingForm({
  targetOptions,
  normalizedDefault,
  onClose,
  onAutoFill,
  onQuotaExceeded,
  isSubmitting,
}) {
  const [selected, setSelected] = useState(targetOptions)
  const [error, setError] = useState('')

  function toggleLanguage(language) {
    setSelected((current) =>
      current.includes(language)
        ? current.filter((item) => item !== language)
        : [...current, language],
    )
  }

  async function handleSubmit(event) {
    event.preventDefault()

    if (selected.length === 0) {
      setError('Select at least one target language.')
      return
    }

    setError('')

    try {
      await onAutoFill(selected)
      onClose()
    } catch (requestError) {
      const responseStatus = requestError?.response?.status
      const providerDetail = String(
        requestError?.response?.data?.detail ||
        requestError?.response?.data?.message ||
        requestError?.response?.data?.title ||
        requestError?.response?.data ||
        '',
      ).toLowerCase()

      const isProviderHighDemand =
        responseStatus === 503 ||
        providerDetail.includes('currently experiencing high demand') ||
        providerDetail.includes('"status": "unavailable"') ||
        providerDetail.includes('status\\":\\"unavailable\\"')

      if (responseStatus === 429 || isProviderHighDemand) {
        onQuotaExceeded?.(requestError)
        setError('')
        return
      }

      setError(requestError?.message || 'Auto-fill failed. Please try again.')
    }
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true">
      <form className="modal" onSubmit={handleSubmit}>
        <h3>Auto-fill Missing Translations</h3>
        <p className="status">
          Uses base language <strong>{normalizedDefault}</strong> text to fill missing values and redo outdated machine translations. Text that a person edited is kept.
        </p>

        {targetOptions.length === 0 ? (
          <p className="empty-state">No target languages available for auto-fill.</p>
        ) : (
          <>
            <div className="selection-actions">
              <button
                type="button"
                className="secondary"
                onClick={() => setSelected(targetOptions)}
                disabled={isSubmitting || selected.length === targetOptions.length}
              >
                Select all
              </button>
              <button
                type="button"
                className="secondary"
                onClick={() => setSelected([])}
                disabled={isSubmitting || selected.length === 0}
              >
                Select none
              </button>
            </div>

            <div className="language-checklist" role="group" aria-label="Target languages">
              {targetOptions.map((language) => (
                <label key={language} className="checkbox-row">
                  <input
                    type="checkbox"
                    checked={selected.includes(language)}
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
          <button type="submit" disabled={isSubmitting || targetOptions.length === 0}>
            {isSubmitting ? 'Filling...' : 'Auto-fill'}
          </button>
        </div>
      </form>
    </div>
  )
}

export default AutoFillMissingModal
