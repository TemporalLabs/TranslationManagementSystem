import TranslationRow from './TranslationRow'

function TranslationTable({ rows, languages, onSaveCell, onDeleteKey, emptyStateMessage = 'No translation keys found for this project.' }) {
  if (rows.length === 0) {
    return <p className="empty-state">{emptyStateMessage}</p>
  }

  return (
    <div className="table-wrap">
      <table className="translations-table">
        <thead>
          <tr>
            <th className="key-header">Key</th>
            {languages.map((language) => (
              <th key={language}>{language}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <TranslationRow
              key={row.key}
              row={row}
              languages={languages}
              onSaveCell={onSaveCell}
              onDeleteKey={onDeleteKey}
            />
          ))}
        </tbody>
      </table>
    </div>
  )
}

export default TranslationTable
