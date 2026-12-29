import { useEffect, useState } from 'react'

function CreateLanguageModal({ isOpen, defaultLanguageCode, onClose, onCreate }) {
  const [languageCode, setLanguageCode] = useState('')
  const [error, setError] = useState('')
  const [isSubmitting, setIsSubmitting] = useState(false)

  useEffect(() => {
    if (!isOpen) {
      return
    }

    setLanguageCode('')
    setError('')
  }, [isOpen])

  if (!isOpen) {
    return null
  }

  async function handleSubmit(event) {
    event.preventDefault()

    const normalized = languageCode.trim().toLowerCase()

    if (!normalized) {
      setError('Language code is required.')
      return
    }

    if (normalized.length > 10) {
      setError('Language code must be 10 characters or fewer.')
      return
    }

    if (defaultLanguageCode && normalized === defaultLanguageCode.trim().toLowerCase()) {
      setError('Base language is already registered.')
      return
    }

    setError('')
    setIsSubmitting(true)

    try {
      await onCreate({ languageCode: normalized })
      setLanguageCode('')
      onClose()
    } catch (createError) {
      setError(createError?.message || 'Failed to add language. Please try again.')
    } finally {
      setIsSubmitting(false)
    }
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true">
      <form className="modal" onSubmit={handleSubmit}>
        <h3>Add Language</h3>

        <label>
          Language code
          <input
            value={languageCode}
            onChange={(event) => setLanguageCode(event.target.value)}
            placeholder="example: es or pt-br"
          />
        </label>

        {error && <p className="error">{error}</p>}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" disabled={isSubmitting}>
            {isSubmitting ? 'Adding...' : 'Add language'}
          </button>
        </div>
      </form>
    </div>
  )
}

export default CreateLanguageModal
