import { useState } from 'react'

function AddKeyModal({ isOpen, defaultLanguageCode, onClose, onCreate }) {
  const [key, setKey] = useState('')
  const [defaultValue, setDefaultValue] = useState('')
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  if (!isOpen) {
    return null
  }

  async function handleSubmit(event) {
    event.preventDefault()

    const normalizedKey = key.trim()
    const normalizedValue = defaultValue.trim()

    if (!normalizedKey) {
      setError('Key is required.')
      return
    }

    if (!normalizedValue) {
      setError('Default language value is required.')
      return
    }

    setError('')
    setIsSaving(true)

    try {
      await onCreate({
        key: normalizedKey,
        languageCode: defaultLanguageCode,
        value: normalizedValue,
      })

      setKey('')
      setDefaultValue('')
      onClose()
    } finally {
      setIsSaving(false)
    }
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true">
      <form className="modal" onSubmit={handleSubmit}>
        <h3>Add Translation Key</h3>

        <label>
          Key
          <input
            value={key}
            onChange={(event) => setKey(event.target.value)}
            placeholder="example: auth.login.title"
          />
        </label>

        <label>
          {defaultLanguageCode} value
          <input
            value={defaultValue}
            onChange={(event) => setDefaultValue(event.target.value)}
            placeholder="Default translation"
          />
        </label>

        {error && <p className="error">{error}</p>}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" disabled={isSaving}>
            {isSaving ? 'Adding...' : 'Add Key'}
          </button>
        </div>
      </form>
    </div>
  )
}

export default AddKeyModal
