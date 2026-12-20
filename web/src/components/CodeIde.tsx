import { autocompletion, completeAnyWord, snippetCompletion, type Completion, type CompletionContext } from '@codemirror/autocomplete'
import { indentWithTab } from '@codemirror/commands'
import { cpp } from '@codemirror/lang-cpp'
import { java } from '@codemirror/lang-java'
import { python } from '@codemirror/lang-python'
import { forceLinting, linter, lintGutter, type Diagnostic } from '@codemirror/lint'
import { Compartment, EditorState } from '@codemirror/state'
import { oneDark } from '@codemirror/theme-one-dark'
import { keymap } from '@codemirror/view'
import { basicSetup, EditorView } from 'codemirror'
import { useEffect, useRef, useState } from 'react'
import { api } from '../api'
import { langLabel, parseMarks, snippets, templates, words, type Lang, type Mark } from '../lib/ideData'
import { sameOutput, type Sample } from '../lib/statement'

export type RunResult = {
  status: string; statusId: number; stdout: string | null; stderr: string | null; compileOutput: string | null
  message: string | null; seconds: number | null; memoryKb: number | null
}

type Props = {
  storageKey: string
  samples?: Sample[]
  languages?: Lang[]
  onSubmit?: (language: Lang, source: string) => Promise<void>
  submitLabel?: string
  submitDisabled?: boolean
  height?: number
}

const langExt = (lang: Lang) => (lang === 'cpp' ? cpp() : lang === 'python' ? python() : java())

function completionSource(lang: Lang) {
  const options: Completion[] = [
    ...words[lang].map((label) => ({ label, type: 'keyword' })),
    ...snippets[lang].map((s) => snippetCompletion(s.template, { label: s.label, detail: s.detail, type: 'snippet', boost: 5 })),
  ]
  return (context: CompletionContext) => {
    const word = context.matchBefore(/[\w#.:]+/)
    if (!word || (word.from === word.to && !context.explicit)) return null
    return { from: word.from, options, validFor: /^[\w#.:]*$/ }
  }
}
const completion = (lang: Lang) => autocompletion({ override: [completionSource(lang), completeAnyWord] })

// Finds unmatched brackets while skipping strings and comments. It cannot replace a compiler, but it catches
// the most common typo before the code is even run.
export function bracketProblems(lang: Lang, text: string): { pos: number; message: string }[] {
  const out: { pos: number; message: string }[] = []
  const stack: { ch: string; pos: number }[] = []
  const pairs: Record<string, string> = { ')': '(', ']': '[', '}': '{' }
  let i = 0
  while (i < text.length) {
    const c = text[i]
    const two = text.slice(i, i + 2)
    if (lang !== 'python' && two === '//') { while (i < text.length && text[i] !== '\n') i++; continue }
    if (lang !== 'python' && two === '/*') { const end = text.indexOf('*/', i + 2); i = end < 0 ? text.length : end + 2; continue }
    if (lang === 'python' && c === '#') { while (i < text.length && text[i] !== '\n') i++; continue }
    if (lang === 'python' && (text.startsWith('"""', i) || text.startsWith("'''", i))) { const q = text.slice(i, i + 3); const end = text.indexOf(q, i + 3); i = end < 0 ? text.length : end + 3; continue }
    if (c === '"' || c === "'") {
      i++
      while (i < text.length && text[i] !== c && text[i] !== '\n') i += text[i] === '\\' ? 2 : 1
      i++
      continue
    }
    if (c === '(' || c === '[' || c === '{') stack.push({ ch: c, pos: i })
    else if (c === ')' || c === ']' || c === '}') {
      const top = stack.pop()
      if (!top || top.ch !== pairs[c]) { out.push({ pos: i, message: `Unmatched '${c}'` }); if (top) stack.push(top) }
    }
    i++
  }
  for (const s of stack) out.push({ pos: s.pos, message: `Unclosed '${s.ch}'` })
  return out.slice(0, 20)
}

function load(key: string, lang: Lang): string {
  try { return localStorage.getItem(`ide:${key}:${lang}`) ?? templates[lang] } catch { return templates[lang] }
}
function save(key: string, lang: Lang, code: string) {
  try { localStorage.setItem(`ide:${key}:${lang}`, code) } catch { /* private mode: nothing to keep */ }
}

const theme = EditorView.theme({
  '&': { height: '100%', backgroundColor: '#020617', fontSize: '14px' },
  '.cm-scroller': { fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, monospace', lineHeight: '1.55' },
  '.cm-gutters': { backgroundColor: '#020617', color: '#475569', border: 'none' },
  '.cm-activeLine, .cm-activeLineGutter': { backgroundColor: 'rgba(34,211,238,0.06)' },
  '&.cm-focused': { outline: '1px solid rgba(34,211,238,0.5)' },
}, { dark: true })

const chip = (ok: boolean | 'warn') =>
  `inline-flex items-center gap-1 rounded-full px-2.5 py-0.5 text-xs font-medium ${ok === true ? 'bg-emerald-500/15 text-emerald-300 ring-1 ring-emerald-500/40' : ok === 'warn' ? 'bg-amber-500/15 text-amber-300 ring-1 ring-amber-500/40' : 'bg-rose-500/15 text-rose-300 ring-1 ring-rose-500/40'}`
const btn = 'rounded-md border border-slate-700 px-3 py-1.5 text-sm transition hover:border-cyan-500 hover:text-cyan-200 disabled:opacity-40'

export default function CodeIde({ storageKey, samples = [], languages = ['cpp', 'python', 'java'], onSubmit, submitLabel = 'Submit', submitDisabled, height = 420 }: Props) {
  const [lang, setLang] = useState<Lang>(languages[0])
  const [stdin, setStdin] = useState('')
  const [sampleIndex, setSampleIndex] = useState<number | null>(null)
  const [result, setResult] = useState<RunResult | null>(null)
  const [running, setRunning] = useState(false)
  const [submitting, setSubmitting] = useState(false)
  const [note, setNote] = useState('')

  const host = useRef<HTMLDivElement>(null)
  const view = useRef<EditorView | null>(null)
  const langRef = useRef(lang)
  const marks = useRef<Mark[]>([])
  const runRef = useRef<() => void>(() => {})
  const langC = useRef(new Compartment())
  const acC = useRef(new Compartment())
  const saveTimer = useRef<number | undefined>(undefined)

  // First sample is the default input, so "Run" does something useful straight away.
  useEffect(() => {
    if (samples.length > 0 && sampleIndex === null) { setSampleIndex(0); setStdin(samples[0].input) }
  }, [samples, sampleIndex])

  useEffect(() => {
    if (!host.current) return
    const initial = languages[0]
    const editor = new EditorView({
      parent: host.current,
      state: EditorState.create({
        doc: load(storageKey, initial),
        extensions: [
          basicSetup,
          keymap.of([indentWithTab, { key: 'Mod-Enter', run: () => { runRef.current(); return true } }]),
          oneDark, theme,
          langC.current.of(langExt(initial)),
          acC.current.of(completion(initial)),
          lintGutter(),
          linter((v) => {
            const doc = v.state.doc
            const diags: Diagnostic[] = bracketProblems(langRef.current, doc.toString())
              .map((p) => ({ from: p.pos, to: Math.min(p.pos + 1, doc.length), severity: 'error' as const, message: p.message }))
            for (const m of marks.current) {
              if (m.line > doc.lines) continue
              const ln = doc.line(m.line)
              const from = m.col ? Math.min(ln.from + m.col - 1, ln.to) : ln.from
              diags.push({ from, to: ln.to > from ? ln.to : Math.min(from + 1, doc.length), severity: m.severity, message: m.message })
            }
            return diags
          }, { delay: 400 }),
          EditorView.updateListener.of((u) => {
            if (!u.docChanged) return
            marks.current = []
            window.clearTimeout(saveTimer.current)
            const code = u.state.doc.toString()
            saveTimer.current = window.setTimeout(() => save(storageKey, langRef.current, code), 400)
          }),
        ],
      }),
    })
    view.current = editor
    return () => { window.clearTimeout(saveTimer.current); editor.destroy(); view.current = null }
    // The editor is created once; language changes are applied through compartments below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [storageKey])

  const source = () => view.current?.state.doc.toString() ?? ''

  function changeLang(next: Lang) {
    const v = view.current
    if (!v) return
    save(storageKey, lang, source())
    langRef.current = next
    marks.current = []
    setLang(next)
    setResult(null)
    v.dispatch({
      effects: [langC.current.reconfigure(langExt(next)), acC.current.reconfigure(completion(next))],
      changes: { from: 0, to: v.state.doc.length, insert: load(storageKey, next) },
    })
  }

  function reset() {
    const v = view.current
    if (!v || !window.confirm('Replace your code with the starter template?')) return
    v.dispatch({ changes: { from: 0, to: v.state.doc.length, insert: templates[lang] } })
  }

  async function run() {
    const code = source()
    if (!code.trim()) { setNote('Write some code first.'); return }
    setRunning(true); setResult(null); setNote('')
    try {
      const r = await api.post<RunResult>('/api/run', { language: lang, source: code, stdin })
      setResult(r)
      marks.current = parseMarks(lang, [r.compileOutput, r.stderr].filter(Boolean).join('\n'))
      if (view.current) forceLinting(view.current)
    } catch (e) {
      setNote((e as Error).message)
    } finally {
      setRunning(false)
    }
  }
  useEffect(() => { runRef.current = run })

  async function submit() {
    if (!onSubmit) return
    setSubmitting(true); setNote('')
    try { await onSubmit(lang, source()) } catch (e) { setNote((e as Error).message) } finally { setSubmitting(false) }
  }

  const expected = sampleIndex !== null && samples[sampleIndex]?.input === stdin ? samples[sampleIndex].output : null
  const finished = result && result.statusId === 3
  const matches = finished && expected !== null ? sameOutput(result.stdout ?? '', expected) : null

  return (
    <div className="overflow-hidden rounded-xl border border-slate-800 bg-slate-900/60 shadow-lg shadow-black/30">
      <div className="flex flex-wrap items-center gap-2 border-b border-slate-800 bg-slate-900 px-3 py-2">
        <span className="mr-1 text-sm font-semibold text-slate-100">Code editor</span>
        <select aria-label="Language" className="rounded-md border border-slate-700 bg-slate-950 px-2 py-1.5 text-sm" value={lang} onChange={(e) => changeLang(e.target.value as Lang)}>
          {languages.map((l) => <option key={l} value={l}>{langLabel[l]}</option>)}
        </select>
        <button type="button" className={btn} onClick={reset}>Reset</button>
        <div className="ml-auto flex items-center gap-2">
          <span className="hidden text-xs text-slate-500 sm:inline">Ctrl+Enter to run</span>
          <button type="button" onClick={run} disabled={running}
            className="rounded-md bg-emerald-500 px-4 py-1.5 text-sm font-semibold text-slate-950 transition hover:bg-emerald-400 disabled:opacity-50">
            {running ? 'Running…' : '▶ Run'}
          </button>
          {onSubmit && (
            <button type="button" onClick={submit} disabled={submitting || submitDisabled}
              className="rounded-md bg-cyan-500 px-4 py-1.5 text-sm font-semibold text-slate-950 transition hover:bg-cyan-400 disabled:opacity-40">
              {submitting ? 'Sending…' : submitLabel}
            </button>
          )}
        </div>
      </div>

      <div ref={host} style={{ height }} className="overflow-hidden" aria-label="Code editor" />

      <div className="grid gap-px border-t border-slate-800 bg-slate-800 md:grid-cols-2">
        <div className="bg-slate-950 p-3">
          <div className="mb-2 flex flex-wrap items-center gap-2">
            <label htmlFor={`stdin-${storageKey}`} className="text-xs font-medium uppercase tracking-wide text-slate-400">Input</label>
            {samples.map((s, i) => (
              <button key={i} type="button" onClick={() => { setSampleIndex(i); setStdin(s.input) }}
                className={`rounded-full px-2.5 py-0.5 text-xs ${sampleIndex === i && stdin === s.input ? 'bg-cyan-500/20 text-cyan-200 ring-1 ring-cyan-500/50' : 'bg-slate-800 text-slate-300 hover:bg-slate-700'}`}>
                Sample {i + 1}
              </button>
            ))}
          </div>
          <textarea id={`stdin-${storageKey}`} value={stdin} spellCheck={false} onChange={(e) => setStdin(e.target.value)} rows={7}
            placeholder="Type the input your program reads…"
            className="h-40 w-full resize-y rounded-md border border-slate-800 bg-slate-900 p-2 font-mono text-sm focus:border-cyan-500 focus:outline-none" />
        </div>

        <div className="bg-slate-950 p-3" aria-live="polite">
          <div className="mb-2 flex flex-wrap items-center gap-2">
            <span className="text-xs font-medium uppercase tracking-wide text-slate-400">Output</span>
            {running && <span className="animate-pulse text-xs text-cyan-300">compiling and running…</span>}
            {result && <span className={chip(result.statusId === 3 ? true : result.statusId === 5 ? 'warn' : false)}>{result.statusId === 3 ? 'Finished' : result.status}</span>}
            {matches === true && <span className={chip(true)}>✓ matches the sample output</span>}
            {matches === false && <span className={chip('warn')}>≠ differs from the sample output</span>}
            {result && <span className="ml-auto text-xs text-slate-500">{result.seconds !== null ? `${result.seconds}s` : ''}{result.memoryKb ? ` · ${Math.round(result.memoryKb / 1024)} MB` : ''}</span>}
          </div>
          <div className="h-40 overflow-auto rounded-md border border-slate-800 bg-slate-900 p-2 font-mono text-sm">
            {!result && !running && !note && <p className="text-slate-500">Run your code to see the result here.</p>}
            {note && <p role="alert" className="text-rose-300">{note}</p>}
            {result?.compileOutput && <pre className="mb-2 whitespace-pre-wrap text-amber-300">{result.compileOutput}</pre>}
            {result?.stdout && <pre className="whitespace-pre-wrap text-slate-100">{result.stdout}</pre>}
            {result?.stderr && <pre className="mt-2 whitespace-pre-wrap text-rose-300">{result.stderr}</pre>}
            {result?.message && <pre className="mt-2 whitespace-pre-wrap text-slate-400">{result.message}</pre>}
            {result && !result.stdout && !result.stderr && !result.compileOutput && !result.message && <p className="text-slate-500">(no output)</p>}
          </div>
          {expected !== null && matches === false && finished && (
            <details className="mt-2 text-xs text-slate-400"><summary className="cursor-pointer">Expected output</summary><pre className="mt-1 whitespace-pre-wrap rounded bg-slate-900 p-2 text-slate-200">{expected}</pre></details>
          )}
        </div>
      </div>
    </div>
  )
}
