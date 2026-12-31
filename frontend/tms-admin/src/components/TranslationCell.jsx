import { useEffect, useState } from 'react'

function TranslationCell({ language, value, isOutdated, onSave }) {
  const [draft, setDraft] = useState(value ?? '')
  const [isSaving, setIsSaving] = useState(false)

  useEffect(() => {
    setDraft(value ?? '')
  }, [value])

  const isMissing = !String(value ?? '').trim()

  async function saveIfChanged() {
    const trimmed = draft.trim()
    const original = String(value ?? '').trim()

    if (trimmed === original) {
      return
    }

    setIsSaving(true)
    try {
      await onSave(language, trimmed)
    } finally {
      setIsSaving(false)
    }
  }

  return (
    <td className={`cell ${isMissing ? 'missing' : ''} ${isOutdated ? 'outdated' : ''}`}>
      <input
        value={draft}
        onChange={(event) => setDraft(event.target.value)}
        onBlur={saveIfChanged}
        title={isOutdated ? `Outdated: the source text changed.\n${draft}` : String(draft ?? '')}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            event.currentTarget.blur()
          }
        }}
        placeholder={isMissing ? 'Missing translation' : ''}
        className="cell-input"
      />
      {isSaving && <span className="cell-saving">Saving...</span>}
    </td>
  )
}

export default TranslationCell
