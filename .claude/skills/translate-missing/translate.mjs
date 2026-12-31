// Feeds an exported TMS file to Claude in small parts and collects the answers.
// Claude sees only numbers and texts; ids, checks and JSON stay here, because they would cost tokens.
// Usage: node translate.mjs [tms-translate.json]. Run it again after every answer.
import { createHash } from 'node:crypto'
import { existsSync, mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs'
import { homedir } from 'node:os'
import { dirname, join, resolve } from 'node:path'

const MAX_PART_CHARS = 20_000 // of expected answer: large parts mean fewer turns, but an answer must fit in one
const MAX_ATTEMPTS = 3
// In the open project, whichever it is, because Claude Code asks before a skill writes elsewhere.
const WORK_FOLDER = resolve('tms-translations')
const PLACEHOLDER = /\{\{[^{}]+\}\}|\{[^{}]+\}|%(?:\d+\$)?[sd](?![A-Za-z])|<\/?[A-Za-z][^<>]*>/g
const ICU = /\{\s*\w+\s*,\s*(plural|select|selectordinal)\s*,/

function newestExport() {
  const folder = join(homedir(), 'Downloads')
  const files = existsSync(folder) ? readdirSync(folder).filter((x) => /^tms-translate( ?\(\d+\))?\.json$/.test(x)) : []
  if (files.length === 0) throw new Error(`No tms-translate.json in ${folder}. Give the path of the exported file.`)
  return files.map((x) => join(folder, x)).sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs)[0]
}

const tokens = (text) =>
  (text.match(PLACEHOLDER) ?? [])
    .map((x) => (x[0] === '<' ? x.match(/^<\/?[A-Za-z0-9]+/)[0].toLowerCase() : x.replace(/\s/g, '')))
    .sort()

function problem(source, answer) {
  if (answer === undefined) return 'missing'
  if (answer === '') return 'empty'
  if (answer === '=') return null
  if (answer === source) return 'same as the source: translate it, or answer = to keep it'
  const [wanted, found] = [tokens(source), tokens(answer)]
  return ICU.test(source) || wanted.join('\0') === found.join('\0') ? null : `must contain exactly ${wanted.join(' ') || 'no placeholders'}`
}

function readAnswers(folder) {
  const answers = new Map() // "fr 12" -> { text, attempts }
  for (const file of answerFiles(folder)) {
    let language = ''
    let last = null
    for (const line of readFileSync(join(folder, file), 'utf8').replace(/^\uFEFF/, '').split(/\r?\n/)) {
      const [, header] = line.match(/^#\s*([\w-]+)\s*$/) ?? []
      const [, number, text] = line.match(/^(\d+)\|(.*)$/) ?? []
      if (header) {
        language = header.toLowerCase()
        last = null
      } else if (number) {
        const id = `${language} ${number}`
        last = { text: text.trim(), attempts: (answers.get(id)?.attempts ?? 0) + 1 }
        answers.set(id, last)
      } else if (last && line.trim()) {
        last.text += `\\n${line.trim()}`
      }
    }
  }
  return answers
}

const answerFiles = (folder) => readdirSync(folder).filter((x) => /^\d+\.txt$/.test(x)).sort((a, b) => parseInt(a) - parseInt(b))

function numberTexts(items) {
  const groups = new Map()
  for (const item of items) {
    const languages = item.languages.join(' ')
    groups.set(languages, [...(groups.get(languages) ?? []), item])
  }
  const texts = []
  const parts = []
  for (const group of groups.values()) {
    let size = Infinity
    for (const item of group) {
      const cost = (item.text.length + 5) * item.languages.length
      if (size + cost > MAX_PART_CHARS) {
        parts.push([])
        size = 0
      }
      size += cost
      const text = { ...item, number: texts.length + 1, line: item.text.replace(/\r?\n/g, '\\n') }
      texts.push(text)
      parts.at(-1).push(text)
    }
  }
  return { texts, parts }
}

function glossaryFor(glossary, part) {
  const all = part.map((x) => x.text.toLowerCase()).join('\n')
  const lines = glossary
    .filter((x) => all.includes(x.term.toLowerCase()) && (!x.language || part[0].languages.includes(x.language)))
    .map((x) => `${x.term} → ${x.language ? `${x.language}: ` : ''}${x.translation || 'keep'}`)
  return lines.length ? [`Glossary: ${lines.join('; ')}`] : []
}

const show = (text, remark) => `${text.number}|${text.line}${remark ? ` ‹${remark}›` : ''}`

function main() {
  const input = resolve(process.argv[2]?.trim() || newestExport())
  const raw = readFileSync(input, 'utf8')
  const pack = JSON.parse(raw)
  if (pack.format !== 'tms-translate/1') throw new Error(`${input} is not a TMS export for translation.`)

  // The name follows the content: a new export never picks up the answers of an old one.
  const id = createHash('sha256').update(raw).digest('hex').slice(0, 8)
  const folder = join(WORK_FOLDER, id)
  mkdirSync(folder, { recursive: true })
  writeFileSync(join(WORK_FOLDER, '.gitignore'), '*\n')

  const { texts, parts } = numberTexts(pack.items)
  const answers = readAnswers(folder)
  const check = (text, language) => {
    const answer = answers.get(`${language} ${text.number}`)
    // A single word such as "SMS" or "Email" may be the same everywhere.
    const same = answer?.text === text.line && !/\s/.test(text.line)
    const value = same ? '=' : answer?.text
    return { value, issue: problem(text.line, value), attempts: answer?.attempts ?? 0 }
  }
  const isOpen = ({ issue, attempts }) => issue && attempts < MAX_ATTEMPTS

  const part = parts.find((x) => x.some((text) => text.languages.some((language) => isOpen(check(text, language)))))
  if (part) {
    const languages = part[0].languages
    const next = join(folder, `${parseInt(answerFiles(folder).at(-1) ?? '0') + 1}.txt`)
    const isNew = part.every((text) => languages.every((language) => check(text, language).attempts === 0))
    const lines = isNew
      ? [`Texts ${part[0].number}-${part.at(-1).number} of ${texts.length} into: ${languages.join(' ')}`, ...glossaryFor(pack.glossary, part), ...part.map((x) => show(x, x.context))]
      : ['Answer only these again:', ...languages.flatMap((language) => {
          const open = part.map((text) => [text, check(text, language)]).filter(([, result]) => isOpen(result))
          return open.length ? [`#${language}`, ...open.map(([text, result]) => show(text, result.issue))] : []
        })]
    console.log([`Write ${next}`, ...lines].join('\n'))
    return
  }

  const translations = {}
  const leftOut = []
  for (const text of texts) {
    for (const language of text.languages) {
      const { value, issue } = check(text, language)
      translations[language] ??= {}
      if (issue) leftOut.push(`${language}: ${text.line} (${issue})`)
      else translations[language][text.id] = value.replaceAll('\\n', '\n')
    }
  }

  const output = join(dirname(input), `tms-translated-${id}.json`)
  writeFileSync(output, JSON.stringify({ format: 'tms-translate-results/1', projectId: pack.projectId, translations }))
  console.log(`Done: ${texts.length} texts, ${Object.entries(translations).map(([language, x]) => `${language} ${Object.keys(x).length}`).join(', ')}.`)
  console.log(`Import this file in the TMS (Translate with Claude): ${output}`)
  if (leftOut.length) console.log(['Left out:', ...leftOut].join('\n'))
}

try {
  main()
} catch (error) {
  console.error(error.message)
  process.exitCode = 1
}
