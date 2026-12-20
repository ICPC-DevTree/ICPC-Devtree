import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api'
import { useFetch } from '../useFetch'
import type { Problem } from '../pages/Problems'

export type RoadmapTopic = {
  topic: string; solved: number; unlocked: boolean; covered: boolean; prerequisites: string[]; missing: string[]
}
export type RoadmapData = {
  source: 'graph' | 'sql'
  degraded: boolean
  nextTopic: string | null
  reason: string
  topics: RoadmapTopic[]
  problems: Problem[]
}
type ResourceLink = { title: string; url: string; source: string }

const card = 'card'

// Only http(s) links are ever rendered as links.
export function safeHref(url: string): string | null {
  try {
    const u = new URL(url)
    return u.protocol === 'https:' || u.protocol === 'http:' ? u.href : null
  } catch {
    return null
  }
}

function Resources({ topic }: { topic: string }) {
  const [links, setLinks] = useState<ResourceLink[] | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function load() {
    setBusy(true)
    setError('')
    try {
      setLinks(await api.get<ResourceLink[]>(`/api/resources?topic=${encodeURIComponent(topic)}`))
    } catch (e) {
      setLinks(null)
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="mt-3">
      <button type="button" onClick={load} disabled={busy}
        className="btn btn-sm">
        {busy ? 'Searching…' : `Learn ${topic}`}
      </button>
      {error && <p role="alert" className="mt-2 text-sm text-rose-400">{error}</p>}
      {links && links.length === 0 && <p className="mt-2 text-sm text-slate-400">No resources found.</p>}
      {links && links.length > 0 && (
        <ul className="mt-2 space-y-1 text-sm">
          {links.map((l) => {
            const href = safeHref(l.url)
            return href && (
              <li key={l.url}>
                <a href={href} target="_blank" rel="noopener noreferrer" className="link !no-underline hover:!underline">{l.title}</a>
                <span className="text-slate-500"> · {l.source}</span>
              </li>
            )
          })}
        </ul>
      )}
    </div>
  )
}

export default function Roadmap() {
  const { data, error, loading } = useFetch<RoadmapData>('/api/roadmap')

  if (error) return <section className={card}><h2 className="font-medium">Roadmap</h2><p role="alert" className="mt-2 text-sm text-rose-400">{error}</p></section>
  if (loading || !data) return <section className={card}><h2 className="font-medium">Roadmap</h2><p className="mt-2 text-sm text-slate-400">Loading…</p></section>

  return (
    <section className={card} aria-label="Topic roadmap">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-medium">Your roadmap</h2>
        <span className="rounded-full border border-slate-700 px-2 py-0.5 text-xs text-slate-400"
          title={data.degraded ? 'The graph database is unreachable, so a simpler method is used.' : undefined}>
          {data.source === 'graph' ? 'Graph (Memgraph)' : data.degraded ? 'Fallback (graph is down)' : 'Standard'}
        </span>
      </div>

      {data.nextTopic ? (
        <>
          <p className="mt-3 text-sm">Next topic: <strong className="text-cyan-300">{data.nextTopic}</strong></p>
          <p className="mt-1 text-sm text-slate-400">{data.reason}</p>
          <ul className="mt-3 space-y-2 text-sm">
            {data.problems.map((p) => (
              <li key={p.id} className="flex justify-between gap-3">
                <Link to={`/problems/${p.id}`} className="link !no-underline hover:!underline">{p.title}</Link>
                <span className="tabular-nums text-slate-400">{p.rating ?? 'unrated'}</span>
              </li>
            ))}
            {data.problems.length === 0 && <li className="text-slate-400">No unsolved problems for this topic yet. Ask an admin to import more problems.</li>}
          </ul>
          <Resources topic={data.nextTopic} />
        </>
      ) : (
        <p className="mt-3 text-sm text-slate-400">{data.reason}</p>
      )}

      <h3 className="mt-5 text-sm font-medium text-slate-300">Topic map</h3>
      <ul className="mt-2 grid gap-2 text-sm sm:grid-cols-2">
        {data.topics.map((t) => (
          <li key={t.topic} className="rounded-md border border-slate-800 px-3 py-2">
            <div className="flex justify-between gap-2">
              <span>{t.topic}</span>
              <span aria-label={t.covered ? 'covered' : t.unlocked ? 'open' : 'locked'}
                className={t.covered ? 'text-emerald-400' : t.unlocked ? 'text-cyan-300' : 'text-slate-500'}>
                {t.covered ? '✓ covered' : t.unlocked ? `${t.solved} solved` : '🔒 locked'}
              </span>
            </div>
            {!t.unlocked && t.missing.length > 0 && <p className="mt-1 text-xs text-slate-500">Needs: {t.missing.join(', ')}</p>}
          </li>
        ))}
      </ul>
    </section>
  )
}
