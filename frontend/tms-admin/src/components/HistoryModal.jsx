import { useEffect, useState } from 'react'
import api from '../api/client'

const AUTHORS = {
  Human: 'Edited by hand',
  Machine: 'Auto-translate',
  Import: 'Import',
  Claude: 'Claude review',
}

function author(change) {
  if (change.isUndo) {
    return 'Undo'
  }

  return change.newValue === null ? 'Deleted' : (AUTHORS[change.origin] ?? change.origin)
}

function describe(change) {
  if (change.cells > 1) {
    return `${change.cells} cells, for example ${change.key} (${change.languageCode})`
  }

  return `${change.key} (${change.languageCode})`
}

function HistoryModal({ projectId, onClose, onUndone }) {
  const [changes, setChanges] = useState(null)
  const [undoingId, setUndoingId] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    let isCancelled = false

    api
      .get('/translations/history', { params: { projectId } })
      .then((response) => {
        if (!isCancelled) {
          setChanges(response.data?.changes ?? [])
        }
      })
      .catch(() => {
        if (!isCancelled) {
          setError('Failed to load recent changes.')
        }
      })

    return () => {
      isCancelled = true
    }
  }, [projectId])

  async function undo(change) {
    if (change.cells > 1 && !window.confirm(`Undo this change to ${change.cells} cells?`)) {
      return
    }

    setUndoingId(change.batchId)
    setError('')

    try {
      const response = await api.post(`/translations/history/${change.batchId}/undo`, null, {
        params: { projectId },
      })
      await onUndone(response.data ?? {})
      onClose()
    } catch {
      setError('Undo failed. Please try again.')
      setUndoingId('')
    }
  }

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" aria-label="Recent changes">
      <div className="modal modal-wide">
        <h3>Recent changes</h3>
        {error && <p className="error">{error}</p>}
        {!changes && !error && <p className="status">Loading...</p>}
        {changes?.length === 0 && <p className="empty-state">No changes recorded yet.</p>}

        {changes?.length > 0 && (
          <ul className="change-list">
            {changes.map((change) => (
              <li key={change.batchId}>
                <div>
                  <strong>{author(change)}</strong>{' '}
                  <span className="change-time">{new Date(change.createdAtUtc).toLocaleString()}</span>
                  <p>{describe(change)}</p>
                  {change.cells === 1 && (
                    <p className="change-values">
                      <del>{change.oldValue || '(empty)'}</del> → {change.newValue ?? '(deleted)'}
                    </p>
                  )}
                </div>
                <button
                  type="button"
                  className="secondary"
                  onClick={() => undo(change)}
                  disabled={Boolean(undoingId)}
                >
                  {undoingId === change.batchId ? 'Undoing...' : 'Undo'}
                </button>
              </li>
            ))}
          </ul>
        )}

        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
        </div>
      </div>
    </div>
  )
}

export default HistoryModal
