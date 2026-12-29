function TranslationQuotaModal({ isOpen, mode = 'quota', message, onClose, onOpenExport }) {
  if (!isOpen) {
    return null
  }

  const isHighDemand = mode === 'high-demand'

  const title = isHighDemand ? 'High demand right now' : 'Free quota reached'
  const statusMessage =
    message ||
    (isHighDemand
      ? 'Translation service is currently experiencing high demand. Please try again later.'
      : 'Too many keys were sent for the free Gemini quota on this request.')

  const helpMessage = isHighDemand
    ? 'Please wait a little and retry. These demand spikes are usually temporary.'
    : 'Translate one language at a time, or export the missing keys and translate them externally.'

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true">
      <div className="modal">
        <h3>{title}</h3>
        <p className="status">
          {statusMessage}
        </p>
        <div className="empty-state">
          {helpMessage}
        </div>
        <div className="modal-actions">
          <button type="button" className="secondary" onClick={onClose}>
            Close
          </button>
          {!isHighDemand && (
            <button type="button" onClick={onOpenExport}>
              Export missing JSON
            </button>
          )}
        </div>
      </div>
    </div>
  )
}

export default TranslationQuotaModal