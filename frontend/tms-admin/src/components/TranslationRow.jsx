import TranslationCell from './TranslationCell'

function TranslationRow({ row, languages, onSaveCell, onDeleteKey, onEditNote }) {
  return (
    <tr>
      <td className="key-cell" title={row.note ? `${row.key}\n${row.note}` : row.key}>
        <div className="key-cell-content">
          <span className="key-text">{row.key}</span>
          <button
            type="button"
            className="secondary small"
            aria-label={`Note for ${row.key}`}
            onClick={() => onEditNote(row)}
          >
            {row.note ? 'Note ✓' : 'Note'}
          </button>
          <button
            type="button"
            className="danger small"
            onClick={() => onDeleteKey(row.key)}
          >
            Delete
          </button>
        </div>
      </td>
      {languages.map((language) => (
        <TranslationCell
          key={`${row.key}-${language}`}
          language={language}
          value={row.values[language] ?? ''}
          isOutdated={row.outdated?.[language] ?? false}
          onSave={(lang, value) => onSaveCell(row.key, lang, value)}
        />
      ))}
    </tr>
  )
}

export default TranslationRow
