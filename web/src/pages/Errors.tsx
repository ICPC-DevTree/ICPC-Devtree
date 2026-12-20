import { Link, useParams } from 'react-router-dom'
import { useAuth } from '../auth'
import { byCode, errors } from '../errorArchive'
import { useFetch } from '../useFetch'

type Count = { verdict: string; count: number }

// Colour and symbol per verdict, taken from the design reference.
const tone: Record<string, { icon: string; text: string; border: string; bar: string }> = {
  WA: { icon: '✕', text: 'text-rose-400', border: 'border-rose-400/40', bar: 'bg-rose-400' },
  TLE: { icon: '⏱', text: 'text-amber-300', border: 'border-amber-300/40', bar: 'bg-amber-300' },
  RTE: { icon: '!', text: 'text-violet-400', border: 'border-violet-400/40', bar: 'bg-violet-400' },
  MLE: { icon: '▦', text: 'text-orange-400', border: 'border-orange-400/40', bar: 'bg-orange-400' },
  CE: { icon: '⚙', text: 'text-slate-300', border: 'border-slate-400/40', bar: 'bg-slate-400' },
}
const toneOf = (short: string) => tone[short] ?? tone.CE

function useVerdicts() {
  const { user } = useAuth()
  // Only signed-in users have a history; the archive itself is public.
  const { data } = useFetch<Count[]>(user ? '/api/progress/verdicts' : null)
  return user && data ? Object.fromEntries(data.map((d) => [d.verdict, d.count])) : null
}

export function ErrorIndex() {
  const counts = useVerdicts()
  const { user } = useAuth()
  const total = counts ? errors.reduce((n, e) => n + (counts[e.verdict] ?? 0), 0) : 0
  return (
    <>
      <h1 className="page-title">Why did my solution fail?</h1>
      <p className="page-sub">What each verdict means, why it happens, and how to avoid it.</p>
      {user && !counts && <p className="mt-2 text-sm text-slate-500">Loading your history…</p>}
      {counts && total > 0 && (
        <section className="card mt-5" aria-label="Your verdicts">
          <h2 className="card-title">Your verdicts · {total}</h2>
          <div className="mt-3 flex h-2.5 overflow-hidden rounded-full bg-slate-800" aria-hidden="true">
            {errors.map((e) => (counts[e.verdict] ?? 0) > 0 && <div key={e.code} className={toneOf(e.short).bar} style={{ width: `${((counts[e.verdict] ?? 0) / total) * 100}%` }} />)}
          </div>
          <ul className="mt-3 flex flex-wrap gap-2">
            {errors.map((e) => <li key={e.code} className={`chip ${toneOf(e.short).text}`}>{toneOf(e.short).icon} {e.short} {counts[e.verdict] ?? 0}</li>)}
          </ul>
        </section>
      )}
      <ul className="mt-5 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {errors.map((e) => {
          const t = toneOf(e.short)
          return (
            <li key={e.code}>
              <Link to={`/errors/${e.code}`} className={`block h-full rounded-2xl border bg-slate-900 p-5 transition-colors hover:bg-slate-800/60 ${t.border}`}>
                <span aria-hidden="true" className={`text-2xl ${t.text}`}>{t.icon}</span>
                <h2 className="mt-3 font-mono text-2xl font-bold text-slate-100">{e.short}</h2>
                <p className="mt-1 font-medium text-slate-200">{e.name}</p>
                {counts && <p className={`mt-1 text-sm ${t.text}`}>{counts[e.verdict] ?? 0} yours</p>}
                <p className="mt-2 text-sm text-slate-400">{e.summary}</p>
              </Link>
            </li>
          )
        })}
      </ul>
      {user && counts && (
        <p className="mt-4 text-sm text-slate-400">
          Counts come from the submissions you synced in the <Link to="/progress" className="link">Progress Tracker</Link>.
        </p>
      )}
    </>
  )
}

export function ErrorPage() {
  const info = byCode[useParams().code ?? '']
  const counts = useVerdicts()
  if (!info) return <p className="text-slate-400">Not found. <Link className="link" to="/errors">Back to the archive</Link></p>

  const list = (items: string[]) => <ul className="mt-2 list-disc space-y-1 pl-5 text-sm text-slate-300">{items.map((i) => <li key={i}>{i}</li>)}</ul>
  const h2 = 'mt-8 font-display text-lg font-semibold'

  return (
    <>
      <h1 className="page-title">{toneOf(info.short).icon} {info.short} · {info.name}</h1>
      <p className="page-sub"><Link to="/errors" className="hover:text-cyan-300">Errors</Link> / {info.short}</p>
      <p className="mt-2 text-slate-300">{info.summary}</p>
      {counts && <p className="mt-2 text-sm text-cyan-300">You have {counts[info.verdict] ?? 0} of these in your synced submissions.</p>}

      <h2 className={h2}>Common causes</h2>{list(info.causes)}
      <h2 className={h2}>Common mistakes</h2>{list(info.mistakes)}
      <h2 className={h2}>Examples</h2>
      {info.examples.map((x) => (
        <figure key={x.title} className="mt-3">
          <figcaption className="mb-1 text-sm text-slate-400">{x.title} ({x.language === 'cpp' ? 'C++' : 'Python'})</figcaption>
          <pre className="overflow-x-auto rounded-xl border border-slate-800 bg-slate-950 p-3 font-mono text-sm"><code>{x.code}</code></pre>
        </figure>
      ))}
      <h2 className={h2}>Prevention checklist</h2>
      <ul className="mt-2 space-y-2 text-sm text-slate-300">
        {info.checklist.map((c) => (
          <li key={c}><label className="flex gap-2"><input type="checkbox" className="mt-1" /><span>{c}</span></label></li>
        ))}
      </ul>
    </>
  )
}
