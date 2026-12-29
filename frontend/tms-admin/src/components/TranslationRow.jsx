import TranslationCell from './TranslationCell'

function TranslationRow({ row, languages, onSaveCell, onDeleteKey }) {
  return (
    <tr>
      <td className="key-cell" title={row.key}>
        <div className="key-cell-content">
          <span className="key-text">{row.key}</span>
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
          onSave={(lang, value) => onSaveCell(row.key, lang, value)}
        />
      ))}
    </tr>
  )
}

export default TranslationRow
