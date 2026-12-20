import { useState } from 'react'
import { api } from '../api'

type Result = {
  cached: boolean
  understanding: {
    inputFormat: string; outputFormat: string; constraints: string[]; edgeCases: string[]
    hints: { nudge: string; idea: string; approach: string }
  }
}

const levels = [
  ['nudge', 'Nudge', 'A small push in the right direction.'],
  ['idea', 'Idea', 'The key insight and the technique.'],
  ['approach', 'Approach', 'A step-by-step outline. This is close to a full solution.'],
] as const

const section = 'card'

export default function Understand() {
  const [statement, setStatement] = useState('')
  const [result, setResult] = useState<Result | null>(null)
  const [shown, setShown] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function run() {
    setBusy(true)
    setError('')
    try {
      setResult(await api.post<Result>('/api/understand', { statement }))
      setShown(0)
    } catch (e) {
      setResult(null)
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const u = result?.understanding
  return (
    <div>
      <h1 className="page-title">Understand a problem</h1>
      <p className="page-sub">Paste a problem statement. You get the formats, constraints, edge cases and three levels of hints, without giving away the solution.</p>

      <div className="mt-5 grid items-start gap-5 lg:grid-cols-[minmax(0,5fr)_minmax(0,6fr)]">
        <section className={`${section} space-y-3`}>
          <label htmlFor="statement" className="eyebrow block">Problem statement</label>
          <textarea id="statement" aria-label="Problem statement" rows={16} maxLength={8000} value={statement} onChange={(e) => setStatement(e.target.value)}
            placeholder="Paste the full statement here (30 to 8000 characters)."
            className="field min-h-72 w-full p-3" />
          <div className="flex items-center justify-between gap-3">
            <span className="text-xs text-slate-400">{statement.length} / 8000</span>
            <button type="button" onClick={run} disabled={busy || statement.trim().length < 30} className="btn btn-primary">
              {busy ? 'Thinking…' : 'Break it down'}
            </button>
          </div>
          {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
        </section>

        <div className="space-y-4">
          {!u && <section className={section}><p className="text-sm text-slate-400">Your breakdown appears here.</p></section>}
          {u && (
            <>
              <p className="text-xs text-slate-500">
                AI can be wrong. Check this against the statement.{result.cached ? ' (Saved answer for this statement.)' : ''}
              </p>
              <section className={section}><h2 className="card-title">Input format</h2><p className="mt-2 whitespace-pre-wrap text-sm text-slate-300">{u.inputFormat}</p></section>
              <section className={section}><h2 className="card-title">Output format</h2><p className="mt-2 whitespace-pre-wrap text-sm text-slate-300">{u.outputFormat}</p></section>
              <section className={section}><h2 className="card-title">Constraints</h2>
                <ul className="mt-2 flex flex-wrap gap-2">{u.constraints.map((c, i) => <li key={i} className="chip chip-accent font-mono">{c}</li>)}</ul></section>
              <section className={section}><h2 className="card-title">Edge cases</h2>
                <ul className="mt-2 flex flex-wrap gap-x-4 gap-y-1 text-sm text-slate-300">{u.edgeCases.map((c, i) => <li key={i}>☐ {c}</li>)}</ul></section>

              <section className={`${section} !border-violet-500/40`}>
                <h2 className="card-title">Hint ladder</h2>
                <p className="mt-1 text-sm text-slate-400">Try on your own first. Open one level at a time.</p>
                <ol className="mt-3 space-y-3">
                  {levels.map(([key, name, note], i) => (
                    <li key={key}>
                      {i < shown ? (
                        <div><h3 className="text-sm font-medium text-cyan-300">✓ L{i + 1} {name}</h3><p className="mt-1 whitespace-pre-wrap text-sm text-slate-300">{u.hints[key]}</p></div>
                      ) : (
                        <button type="button" disabled={i > shown} onClick={() => setShown(i + 1)} className="btn btn-sm">
                          {i > shown ? '🔒 ' : ''}Show {name.toLowerCase()} <span className="font-normal text-slate-500">· {note}</span>
                        </button>
                      )}
                    </li>
                  ))}
                </ol>
              </section>
            </>
          )}
        </div>
      </div>
    </div>
  )
}
