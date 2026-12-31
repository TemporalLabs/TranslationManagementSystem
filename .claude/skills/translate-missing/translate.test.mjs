import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, utimesSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'

const script = fileURLToPath(new URL('./translate.mjs', import.meta.url))

function setUp(items, glossary = []) {
  const dir = mkdtempSync(join(tmpdir(), 'tms-test-'))
  const file = join(dir, 'tms-translate.json')
  writeFileSync(file, JSON.stringify({ format: 'tms-translate/1', projectId: 'p', sourceLanguage: 'en', glossary, items }))
  const run = () => execFileSync(process.execPath, [script, file], { encoding: 'utf8', cwd: dir })
  return {
    dir,
    run,
    answer: (output, text) => writeFileSync(output.match(/^Write (.+)$/m)[1], text),
    result: () => JSON.parse(readFileSync(join(dir, readdirSync(dir).find((x) => x.startsWith('tms-translated-'))), 'utf8')),
  }
}

const item = (id, text, languages = ['fr', 'hi'], context) => ({ id, text, languages, context })

test('lists each text once and never shows ids', () => {
  const t = setUp([item('aaa', 'Save changes'), item('bbb', 'Open', ['fr', 'hi'], 'door.open')], [{ term: 'TMS', language: '', translation: '' }, { term: 'open', language: 'fr', translation: 'Ouvrir' }])
  const output = t.run()
  assert.match(output, /^1\|Save changes\n2\|Open ‹door\.open›$/m)
  assert.match(output, /fr hi/)
  assert.match(output, /open → fr: Ouvrir/)
  assert.doesNotMatch(output, /aaa|TMS/)
})

test('writes the results file when everything is answered', () => {
  const t = setUp([item('aaa', 'Save changes'), item('bbb', 'SMS')])
  t.answer(t.run(), '\uFEFF#fr\r\n1|Enregistrer\r\n2|SMS\r\n#hi\r\n1|सहेजें\r\n2|=\r\n')
  assert.match(t.run(), /^Done/)
  assert.deepEqual(t.result(), {
    format: 'tms-translate-results/1',
    projectId: 'p',
    translations: { fr: { aaa: 'Enregistrer', bbb: '=' }, hi: { aaa: 'सहेजें', bbb: '=' } },
  })
})

test('asks again only for what is missing or broken', () => {
  const t = setUp([item('aaa', 'Hello {{name}}'), item('bbb', 'Save changes')])
  t.answer(t.run(), '#fr\n1|Bonjour\n2|Enregistrer\n#hi\n1|नमस्ते {{name}}\n')
  const again = t.run()
  assert.match(again, /#fr\n1\|Hello \{\{name\}\} ‹.*\{\{name\}\}.*›\n#hi\n2\|Save changes/)
  assert.doesNotMatch(again, /Bonjour|नमस्ते/)
  t.answer(again, '#fr\n1|Bonjour {{name}}\n#hi\n2|सहेजें\n')
  assert.match(t.run(), /^Done/)
  assert.equal(t.result().translations.fr.aaa, 'Bonjour {{name}}')
})

test('a sentence left in English is asked again, unless it is kept on purpose', () => {
  const t = setUp([item('aaa', 'Save changes', ['fr'])])
  t.answer(t.run(), '#fr\n1|Save changes')
  const again = t.run()
  assert.match(again, /^1\|Save changes ‹/m)
  t.answer(again, '#fr\n1|=')
  assert.match(t.run(), /^Done/)
})

test('gives up on a text after three bad answers and says so', () => {
  const t = setUp([item('aaa', 'Hi {{x}}', ['fr'])])
  for (let i = 0; i < 3; i++) t.answer(t.run(), '#fr\n1|Salut')
  assert.match(t.run(), /^Done[\s\S]*Left out[\s\S]*Hi \{\{x\}\}/)
  assert.deepEqual(t.result().translations, { fr: {} })
})

test('splits large exports, continues after an interruption, and keeps line breaks', () => {
  const t = setUp([item('aaa', `Line\n${'long '.repeat(3000)}`, ['fr']), item('bbb', `More ${'text '.repeat(3000)}`, ['fr'])])
  const first = t.run()
  assert.match(first, /^1\|Line\\nlong/m)
  assert.doesNotMatch(first, /^2\|/m)
  t.answer(first, '#fr\n1|Ligne\\nlongue')
  const second = t.run()
  assert.match(second, /^2\|More/m)
  assert.equal(t.run(), second)
  t.answer(second, '#fr\n2|Plus')
  t.run()
  assert.equal(t.result().translations.fr.aaa, 'Ligne\nlongue')
})

test('texts that need different languages are not mixed', () => {
  const t = setUp([item('aaa', 'One text', ['fr']), item('bbb', 'Two texts', ['hi']), item('ccc', 'Three texts', ['fr'])])
  const output = t.run()
  assert.match(output, /One text\n2\|Three texts/)
  assert.doesNotMatch(output, /Two texts/)
})

test('without a path it takes the newest export in Downloads', () => {
  const home = mkdtempSync(join(tmpdir(), 'tms-test-'))
  const env = { ...process.env, HOME: home, USERPROFILE: home }
  const run = () => execFileSync(process.execPath, [script, ''], { encoding: 'utf8', env, cwd: home, stdio: 'pipe' })
  assert.throws(run, /No tms-translate\.json/)

  mkdirSync(join(home, 'Downloads'))
  const save = (name, text, time) => {
    const file = join(home, 'Downloads', name)
    writeFileSync(file, JSON.stringify({ format: 'tms-translate/1', projectId: 'p', glossary: [], items: [item('aaa', text)] }))
    utimesSync(file, time, time)
  }
  save('tms-translate.json', 'Older text', 1000)
  save('tms-translate (1).json', 'Newer text', 2000)
  save('tms-translated-12345678.json', 'Not an export', 3000)
  assert.match(run(), /1\|Newer text/)
})

test('works in any project and keeps its files out of that project\'s git', () => {
  const t = setUp([item('aaa', 'Save changes', ['fr'])])
  const target = t.run().match(/^Write (.+)$/m)[1]
  assert.ok(target.startsWith(join(t.dir, 'tms-translations')), target)
  assert.equal(readFileSync(join(t.dir, 'tms-translations', '.gitignore'), 'utf8'), '*\n')
})
