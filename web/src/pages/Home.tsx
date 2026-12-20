import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { modules } from '../modules'

type Stats = { problems: number; tags: number; users: number; teams: number; contests: number }

export default function Home() {
  const [stats, setStats] = useState<Stats | null>(null)
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    const abort = new AbortController()
    fetch('/api/meta/stats', { signal: abort.signal })
      .then((r) => (r.ok ? r.json() : Promise.reject(new Error(String(r.status)))))
      .then(setStats)
      .catch(() => !abort.signal.aborted && setFailed(true))
    return () => abort.abort()
  }, [])

  const tiles = [
    ['Problems', stats?.problems],
    ['Topics', stats?.tags],
    ['Students', stats?.users],
    ['Teams', stats?.teams],
    ['Contests', stats?.contests],
  ] as const

  return (
    <>
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="max-w-2xl">
          <h1 className="page-title text-4xl">Know exactly what to solve next.</h1>
          <p className="page-sub">ICPC-DevTree maps your training, finds your weak topics and gives coaches the whole picture.</p>
          <p role="status" className="mt-2 text-sm text-slate-400">
            {stats
              ? `${stats.problems} problems across ${stats.tags} topics are ready.`
              : failed
                ? 'The API is not reachable. Start the backend, then reload.'
                : 'Connecting to the API…'}
          </p>
        </div>
        <div className="flex gap-3">
          <Link to="/progress" className="btn btn-primary">Start training</Link>
          <Link to="/problems" className="btn">Explore problems</Link>
        </div>
      </div>

      <dl className="mt-6 grid grid-cols-2 gap-4 sm:grid-cols-3 lg:grid-cols-5">
        {tiles.map(([label, value]) => (
          <div key={label} className="stat">
            <dd className="stat-value text-2xl">{value ?? '–'}</dd>
            <dt className="mt-1 text-sm text-slate-400">{label}</dt>
          </div>
        ))}
      </dl>

      <ul className="mt-6 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {modules.map((m) => (
          <li key={m.path}>
            <Link
              to={m.path}
              className="block h-full min-h-32 rounded-2xl border border-slate-800 bg-slate-900 p-5 transition-colors hover:border-cyan-500/50 focus-visible:outline-2 focus-visible:outline-cyan-400"
            >
              <h2 className="font-display text-lg font-semibold text-slate-100">{m.name}</h2>
              <p className="mt-2 text-sm text-slate-400">{m.summary}</p>
            </Link>
          </li>
        ))}
      </ul>

      <section className="card mt-6" aria-label="How it works">
        <h2 className="card-title">How it works</h2>
        <ol className="mt-3 flex flex-wrap gap-2">
          {['Link your handle', 'See your compass', 'Train with a plan'].map((t, i) => (
            <li key={t} className="chip">{i + 1} · {t}</li>
          ))}
        </ol>
      </section>
      <p className="mt-6 text-sm text-slate-400">Built for BATU ICPC · Judge Hackathon 2026</p>
    </>
  )
}
