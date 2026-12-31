import { useState } from 'react'

function CreateProjectModal({ projects, selectedProjectId, onClose, onCreate }) {
  const [name, setName] = useState('')
  const [defaultLanguageCode, setDefaultLanguageCode] = useState('en')
  const [copyFrom, setCopyFrom] = useState(selectedProjectId)
  const [created, setCreated] = useState(null)
  const [copied, setCopied] = useState(false)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  async function handleSubmit(event) {
    event.preventDefault()

    if (!name.trim() || !defaultLanguageCode.trim()) {
      setError('Name and base language are required.')
      return
    }

    setError('')
    setIsSaving(true)

    try {
      setCreated(
        await onCreate({
          name: name.trim(),
          defaultLanguageCode: defaultLanguageCode.trim().toLowerCase(),
          copyLanguagesFromProjectId: copyFrom || null,
        }),
      )
    } catch (requestError) {
      const reply = requestError?.response?.data
      setError(typeof reply === 'string' && reply ? reply : 'Failed to create the project.')
    } finally {
      setIsSaving(false)
    }
  }

  if (created) {
    const settings = `PROJECT_ID = "${created.projectId}"\nAPI_KEY = "${created.apiKey}"`

    return (
      <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Project created">
        <div className="modal">
          <h3>Project {created.name} created</h3>
          <p>
            <strong>Copy the API key now.</strong> It is shown only this once. The app that uses these translations needs
            both values.
          </p>
          <label>
            Project ID and API key
            <textarea rows={3} readOnly value={settings} onFocus={(event) => event.target.select()} />
          </label>
          <div className="modal-actions">
            <button
              type="button"
              className="secondary"
              onClick={async () => {
                try {
                  await navigator.clipboard.writeText(settings)
                  setCopied(true)
                } catch {
                  setError('Copying is blocked here. Select the text and press Ctrl+C.')
                }
              }}
            >
              {copied ? 'Copied' : 'Copy'}
            </button>
            <button type="button" onClick={onClose}>
              Done
            </button>
          </div>
          {error && <p className="error">{error}</p>}
        </div>
      </div>
    )
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="New project">
      <form className="modal" onSubmit={handleSubmit}>
        <h3>New project</h3>

        <label>
          Name
          <input value={name} maxLength={200} onChange={(event) => setName(event.target.value)} autoFocus />
        </label>

        <label>
          Base language
          <input
            value={defaultLanguageCode}
            maxLength={10}
            onChange={(event) => setDefaultLanguageCode(event.target.value)}
          />
        </label>

        <label>
          Start with the languages of
          <select value={copyFrom} onChange={(event) => setCopyFrom(event.target.value)}>
            <option value="">No project (add languages later)</option>
            {projects.map((project) => (
              <option key={project.projectId} value={project.projectId}>
                {project.name}
              </option>
            ))}
          </select>
        </label>

        {error && <p className="error">{error}</p>}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" disabled={isSaving}>
            {isSaving ? 'Creating...' : 'Create project'}
          </button>
        </div>
      </form>
    </div>
  )
}

export default CreateProjectModal
