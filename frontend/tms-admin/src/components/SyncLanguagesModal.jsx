import { useEffect, useState } from 'react'
import api from '../api/client'

const sync = async (projectId, apply) =>
  (await api.post(`/projects/${projectId}/languages/sync`, null, { params: { apply } })).data

function SyncLanguagesModal({ project, onClose, onSynced }) {
  const [preview, setPreview] = useState(null)
  const [isSaving, setIsSaving] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    let isCurrent = true
    sync(project.projectId, false).then(
      (data) => isCurrent && setPreview(data),
      () => isCurrent && setError('Failed to compare the projects.'),
    )
    return () => {
      isCurrent = false
    }
  }, [project.projectId])

  async function apply() {
    setIsSaving(true)
    setError('')

    try {
      const { projects } = await sync(project.projectId, true)
      await onSynced(projects.filter((item) => item.added.length > 0).length)
      onClose()
    } catch {
      setError('Failed to add the languages.')
      setIsSaving(false)
    }
  }

  const changes = preview?.projects.filter((item) => item.added.length > 0) ?? []

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Sync languages">
      <div className="modal modal-large">
        <h3>Sync languages from {project.name}</h3>
        <p>
          Adds the languages of <strong>{project.name}</strong> to all other projects. No language, key or translation is
          removed or copied.
        </p>

        {!preview && !error && <p className="status">Comparing the projects...</p>}
        {preview && (
          <p className="status">
            {project.name} has {preview.languages.length} language(s): {preview.languages.join(', ')}.
            {changes.length === 0 && ' All other projects already have them.'}
          </p>
        )}

        {changes.length > 0 && (
          <ul className="change-list">
            {changes.map((item) => (
              <li key={item.projectId}>
                <div>
                  <strong>{item.name}</strong>
                  <p>
                    Adds {item.added.length}: {item.added.join(', ')}
                  </p>
                  {item.autoTranslateEnabled && (
                    <p className="error">
                      The auto-translate schedule is on here, so Gemini will translate the new languages. Turn it off first
                      if you do not want to pay for that.
                    </p>
                  )}
                </div>
              </li>
            ))}
          </ul>
        )}

        {error && <p className="error">{error}</p>}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
          {changes.length > 0 && (
            <button type="button" onClick={apply} disabled={isSaving}>
              {isSaving ? 'Adding...' : `Add to ${changes.length} project(s)`}
            </button>
          )}
        </div>
      </div>
    </div>
  )
}

export default SyncLanguagesModal
