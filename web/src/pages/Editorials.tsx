import { Link, useSearchParams } from 'react-router-dom'
import { useFetch } from '../useFetch'
import { levels, Select } from './Problems'

type Summary = { id: number; problemId: number; problemTitle: string; source: string; year: number | null; rating: number | null; author: string | null }

const levelOf = (r: number | null) => (r === null ? 'Unrated' : r < 1200 ? 'Beginner' : r < 1600 ? 'Intermediate' : r < 2100 ? 'Advanced' : 'Expert')

export default function Editorials() {
  const [params, setParams] = useSearchParams()
  const { data, error, loading } = useFetch<Summary[]>(`/api/editorials?${params}`)
  const options = useFetch<{ years: number[] }>('/api/problems/filters')

  const set = (key: string, value: string) => {
    const next = new URLSearchParams(params)
    if (value) next.set(key, value)
    else next.delete(key)
    setParams(next)
  }

  // Grouped by year, then level (the API returns them in that order).
  const groups = new Map<string, Summary[]>()
  for (const e of data ?? []) {
    const key = `${e.year ?? 'Unknown year'} · ${levelOf(e.rating)}`
    groups.set(key, [...(groups.get(key) ?? []), e])
  }

  return (
    <>
      <h1 className="page-title">Editorial archive</h1>
      <p className="page-sub"><Link to="/problems" className="hover:text-cyan-300">← Problem Library</Link></p>
      <div className="card mt-5 flex flex-wrap gap-2 !p-4">
        <Select label="Year" value={params.get('year') ?? ''} options={(options.data?.years ?? []).map((y) => [String(y), String(y)] as const)} onChange={(v) => set('year', v)} />
        <Select label="Level" value={params.get('level') ?? ''} options={[...levels]} onChange={(v) => set('level', v)} />
      </div>
      <p role="status" className="mt-4 text-sm text-slate-400">
        {error ?? (loading ? 'Loading…' : data?.length ? '' : 'No editorials yet.')}
      </p>
      {[...groups].map(([name, items]) => (
        <section key={name} className="mt-4">
          <h2 className="text-sm font-semibold text-slate-300">{name}</h2>
          <ul className="mt-2 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
            {items.map((e) => (
              <li key={e.id}>
                <Link to={`/problems/${e.problemId}`} className="block h-full rounded-2xl border border-slate-800 bg-slate-900 p-4 transition-colors hover:border-cyan-500/50">
                  <div className="flex items-start justify-between gap-3">
                    <span className="font-display text-lg font-semibold text-slate-100">{e.problemTitle}</span>
                    <span className={`chip chip-accent shrink-0 font-mono ${e.rating ? '' : '!border-slate-700 !text-slate-400'}`}>{e.rating ?? '—'}</span>
                  </div>
                  <p className="mt-3 text-xs text-slate-400">{e.source}{e.author ? ` · ${e.author}` : ''}</p>
                </Link>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  )
}
