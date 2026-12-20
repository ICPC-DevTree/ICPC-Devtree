import { useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api'
import BarChart from '../components/BarChart'
import Roadmap from '../components/Roadmap'
import { useFetch } from '../useFetch'
import type { Problem } from './Problems'

type Data = {
  handle: string | null
  recommended: Problem[]
  summary: {
    solved: number; attempted: number; submissions: number; currentStreak: number; longestStreak: number; targetRating: number
    byRating: { rating: number | null; solved: number }[]
    byTopic: { topic: string; solved: number; attempted: number }[]
    weakTopics: { topic: string; reason: string }[]
    last30Days: { date: string; submissions: number; solved: number }[]
  }
}
type Status = { state: 'never' | 'queued' | 'running' | 'done' | 'failed'; message: string | null }

const card = 'card'

function SyncBar({ onFinished }: { onFinished: () => void }) {
  const [status, setStatus] = useState<Status | null>(null)
  const [error, setError] = useState('')
  const busy = status?.state === 'queued' || status?.state === 'running'

  useEffect(() => {
    api.get<Status>('/api/progress/status').then(setStatus).catch(() => {})
  }, [])

  // Poll only while a job is in flight.
  useEffect(() => {
    if (!busy) return
    const timer = setInterval(async () => {
      const next = await api.get<Status>('/api/progress/status').catch(() => null)
      if (!next) return
      setStatus(next)
      if (next.state === 'done' || next.state === 'failed') onFinished()
    }, 2000)
    return () => clearInterval(timer)
  }, [busy, onFinished])

  async function sync() {
    setError('')
    try {
      setStatus(await api.post<Status>('/api/progress/sync'))
    } catch (e) {
      setError((e as Error).message)
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-3">
      <button type="button" onClick={sync} disabled={busy}
        className="btn btn-primary">
        {busy ? 'Syncing…' : 'Sync from Codeforces'}
      </button>
      <span role="status" className={`text-sm ${error || status?.state === 'failed' ? 'text-rose-400' : 'text-slate-400'}`}>
        {error || status?.message}
      </span>
    </div>
  )
}

export default function Progress() {
  const offset = -new Date().getTimezoneOffset()
  const { data, error, reload } = useFetch<Data>(`/api/progress?utcOffset=${offset}`)
  const summary = data?.summary

  // Memoised so the charts are rebuilt only when the data changes.
  const charts = useMemo(() => {
    if (!summary) return null
    const topics = summary.byTopic.filter((t) => t.solved > 0).slice(0, 12)
    return {
      days: {
        labels: summary.last30Days.map((d) => d.date.slice(5)),
        values: summary.last30Days.map((d) => d.solved),
        notes: summary.last30Days.map((d) => `${d.submissions} submissions`),
      },
      ratings: {
        labels: summary.byRating.map((b) => (b.rating === null ? 'Unrated' : String(b.rating))),
        values: summary.byRating.map((b) => b.solved),
      },
      topics: {
        labels: topics.map((t) => t.topic),
        values: topics.map((t) => t.solved),
        notes: topics.map((t) => `${t.attempted} tried`),
      },
    }
  }, [summary])

  if (error) return <p className="text-rose-400">{error}</p>
  if (!data || !summary || !charts) return <p className="text-slate-400">Loading…</p>

  // Without a handle and without any solved problem there is nothing to chart yet.
  if (!data.handle && summary.solved === 0 && summary.attempted === 0)
    return (
      <div className="space-y-6">
        <h1 className="page-title">My Compass</h1>
        <p className="text-slate-400">
          Mark problems as solved from the <Link to="/problems" className="link">Problem Library</Link>, or add your
          Codeforces handle in your <Link to="/profile" className="link">profile</Link> to import your history.
        </p>
        <Roadmap />
      </div>
    )

  const tiles = [
    ['Problems solved', summary.solved],
    ['Problems tried', summary.attempted],
    ['Current streak (days)', summary.currentStreak],
    ['Longest streak (days)', summary.longestStreak],
  ] as const

  return (
    <div className="space-y-6">
      <div className="space-y-3">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h1 className="page-title">My Compass</h1>
            <p className="page-sub">Progress Tracker{data.handle ? ` · Codeforces: ${data.handle}` : ''}</p>
          </div>
          {data.handle && <SyncBar onFinished={reload} />}
        </div>
        {!data.handle && (
          <p className="text-sm text-slate-400">
            No Codeforces handle yet. Add one in your <Link to="/profile" className="link">profile</Link> to import your history,
            or keep marking problems as solved.
          </p>
        )}
        <p className="text-sm text-slate-400">
          Solutions failing? See the <Link to="/errors" className="link">Error Archive</Link>, with your verdict counts.
        </p>
      </div>

      <dl className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        {tiles.map(([label, value]) => (
          <div key={label} className="stat">
            <dt className="eyebrow">{label}</dt>
            <dd className="stat-value">{value}</dd>
          </div>
        ))}
      </dl>

      {data.recommended[0] && (
        <section className="rounded-2xl border border-amber-400/40 bg-slate-900 p-5" aria-label="Next best problem">
          <p className="eyebrow">★ Next best problem</p>
          <h2 className="mt-2 font-display text-2xl font-bold text-slate-100">{data.recommended[0].title}</h2>
          <div className="mt-2 flex flex-wrap gap-2">
            {data.recommended[0].rating && <span className="chip chip-accent font-mono">{data.recommended[0].rating}</span>}
            {data.recommended[0].tags.slice(0, 3).map((t) => <span key={t} className="chip">{t}</span>)}
          </div>
          <div className="mt-4 flex gap-3">
            <Link to={`/problems/${data.recommended[0].id}`} className="btn btn-primary">Solve</Link>
            <Link to="/understand" className="btn">Understand</Link>
          </div>
        </section>
      )}

      <BarChart title="Solved in the last 30 days" unit="Solved" {...charts.days} />
      <div className="grid gap-6 lg:grid-cols-2 [&>*]:min-w-0">
        <BarChart title="Solved by rating" unit="Solved" height={320} {...charts.ratings} />
        <BarChart title="Solved by topic (top 12)" unit="Solved" height={320} horizontal {...charts.topics} />
      </div>

      <Roadmap />

      <div className="grid gap-6 lg:grid-cols-2">
        <section className={card}>
          <h2 className="card-title">Weak topics</h2>
          <ul className="mt-3 space-y-2 text-sm">
            {summary.weakTopics.map((w) => (
              <li key={w.topic} className="flex justify-between gap-3">
                <Link to={`/problems?tag=${encodeURIComponent(w.topic)}&sort=rating`} className="link !no-underline hover:!underline">{w.topic}</Link>
                <span className="text-slate-400">{w.reason}</span>
              </li>
            ))}
          </ul>
        </section>
        <section className={card}>
          <h2 className="card-title">Solve next (around {summary.targetRating})</h2>
          <ul className="mt-3 space-y-2 text-sm">
            {data.recommended.map((p) => (
              <li key={p.id} className="flex justify-between gap-3">
                <Link to={`/problems/${p.id}`} className="link !no-underline hover:!underline">{p.title}</Link>
                <span className="tabular-nums text-slate-400">{p.rating}</span>
              </li>
            ))}
            {data.recommended.length === 0 && <li className="text-slate-400">No unsolved problems in this range. An admin can import the Codeforces problem set.</li>}
          </ul>
        </section>
      </div>
    </div>
  )
}
