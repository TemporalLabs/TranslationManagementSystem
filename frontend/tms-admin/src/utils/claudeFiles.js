export function downloadJson(name, content) {
  const url = URL.createObjectURL(new Blob([JSON.stringify(content, null, 1)], { type: 'application/json' }))
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  URL.revokeObjectURL(url)
}

/** claude.ai may wrap its JSON in a code block. */
export async function readJson(file) {
  const text = await file.text()
  return JSON.parse(text.slice(text.indexOf('{'), text.lastIndexOf('}') + 1))
}
