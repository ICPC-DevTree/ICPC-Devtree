import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api } from '../api'
import { useAuth } from '../auth'
import { useFetch } from '../useFetch'
import { prefetchProblemPage, useProblemLibrary } from '../lib/useProblemLibrary'

export type Problem = {
  id: number; source: string; externalId: string; title: string; year: number | null
  rating: number | null; statementUrl: string; tags: string[]; hasEditorial: boolean
}

export const levels = [
  ['beginner', 'Beginner (below 1200)'],
  ['intermediate', 'Intermediate (1200–1599)'],
  ['advanced', 'Advanced (1600–2099)'],
  ['expert', 'Expert (2100+)'],
  ['unrated', 'Unrated'],
] as const

const control = 'field'
const button = 'btn btn-sm'

// Rating colours follow the reference: grey, green, cyan, blue, violet.
export const ratingColor = (r: number | null) =>
  r === null ? 'text-slate-500' : r < 1200 ? 'text-slate-300' : r < 1400 ? 'text-emerald-400' : r < 1600 ? 'text-cyan-300' : r < 1900 ? 'text-blue-400' : 'text-violet-400'

export function Select({ label, value, options, onChange }: {
  label: string; value: string; options: (readonly [string, string])[]; onChange: (v: string) => void
}) {
  return (
    <select aria-label={label} className={control} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">{label}: all</option>
      {options.map(([v, text]) => <option key={v} value={v}>{text}</option>)}
    </select>
  )
}

function AdminImport({ onDone }: { onDone: () => void }) {
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)

  async function run(source: 'codeforces' | 'curated') {
    setBusy(true)
    setMessage('Importing… this can take a minute.')
    try {
      const r = await api.post<{ added: number; updated: number }>(`/api/admin/import/${source}`)
      setMessage(`Added ${r.added}, updated ${r.updated}.`)
      onDone()
    } catch (e) {
      setMessage((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="mt-4 flex flex-wrap items-center gap-2">
      <button type="button" className={button} disabled={busy} onClick={() => run('codeforces')}>Import from Codeforces</button>
      <button type="button" className={button} disabled={busy} onClick={() => run('curated')}>Import ICPC/ECPC list</button>
      <span role="status" className="text-sm text-slate-400">{message}</span>
    </div>
  )
}

export default function Problems() {
  const { user } = useAuth()
  const [params, setParams] = useSearchParams()
  // Always ask for one small page (20 problems); Next/Previous load the following ones on demand.
  // The address is built in a fixed order, so the same page always has the same address (and the same cache entry).
  const pageNumber = Math.max(1, Math.floor(Number(params.get('page'))) || 1)
  const libraryUrl = (n: number) => {
    const q = new URLSearchParams()
    for (const key of ['search', 'level', 'tag', 'year', 'source', 'sort']) {
      const v = params.get(key)
      if (v) q.set(key, v)
    }
    if (n > 1) q.set('page', String(n))
    q.set('pageSize', '20')
    return `/api/problems?${q.toString()}`
  }
  const { data, error, loading, reload } = useProblemLibrary<{ items: Problem[]; total: number; page: number; pageSize: number }>(libraryUrl(pageNumber))
  const filters = useFetch<{ sources: string[]; years: number[]; tags: string[] }>('/api/problems/filters')

  const set = (key: string, value: string) => {
    const next = new URLSearchParams(params)
    if (value) next.set(key, value)
    else next.delete(key)
    if (key !== 'page') next.delete('page') // a new filter starts at page 1
    setParams(next, { replace: key === 'search' })
  }

  const get = (key: string) => params.get(key) ?? ''

  // The search box keeps its own text and only asks the server once typing pauses (one request per word, not per key).
  const [text, setText] = useState(get('search'))
  const urlSearch = get('search')
  useEffect(() => {
    if (text === urlSearch) return
    const t = window.setTimeout(() => set('search', text.trim()), 400)
    return () => window.clearTimeout(t)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text])
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1
  const page = pageNumber

  // Quietly load the next page once this one is on screen, so "Next" is instant.
  const nextUrl = libraryUrl(page + 1)
  const hasNext = !!data && !loading && page < pages
  useEffect(() => {
    if (!hasNext) return
    const t = window.setTimeout(() => prefetchProblemPage(nextUrl), 300)
    return () => window.clearTimeout(t)
  }, [hasNext, nextUrl])

  // A page number past the end (an old link, or problems were deleted) goes to the last page instead of showing an empty list.
  const pastEnd = !!data && !loading && page > pages
  useEffect(() => {
    if (!pastEnd) return
    const next = new URLSearchParams(params)
    if (pages > 1) next.set('page', String(pages))
    else next.delete('page')
    setParams(next, { replace: true })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pastEnd, pages])

  return (
    <>
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div>
          <h1 className="page-title">Problem Library</h1>
          <p role="status" className="page-sub">
            {error ?? (loading || !data ? 'Loading…' : `${data.total} problems`)}
            {error && <button type="button" className={`${button} ml-3`} onClick={reload}>Try again</button>}
          </p>
        </div>
        <Link to="/editorials" className="btn btn-sm">Editorial archive</Link>
      </div>
      {user?.roles.includes('Admin') && <AdminImport onDone={() => { reload(); filters.reload() }} />}

      <div className="card mt-5 flex flex-wrap gap-2 !p-4">
        <input aria-label="Search" type="search" placeholder="Search title or ID" maxLength={100} className={`${control} min-w-52 flex-1`}
          value={text} onChange={(e) => setText(e.target.value)} />
        <Select label="Level" value={get('level')} options={[...levels]} onChange={(v) => set('level', v)} />
        <Select label="Topic" value={get('tag')} options={(filters.data?.tags ?? []).map((t) => [t, t] as const)} onChange={(v) => set('tag', v)} />
        <Select label="Year" value={get('year')} options={(filters.data?.years ?? []).map((y) => [String(y), String(y)] as const)} onChange={(v) => set('year', v)} />
        <Select label="Source" value={get('source')} options={(filters.data?.sources ?? []).map((s) => [s, s] as const)} onChange={(v) => set('source', v)} />
        <select aria-label="Sort" className={control} value={get('sort')} onChange={(e) => set('sort', e.target.value)}>
          <option value="">Newest</option>
          <option value="rating">Easiest first</option>
          <option value="-rating">Hardest first</option>
        </select>
      </div>

      <div className={`mt-3 h-0.5 overflow-hidden rounded bg-slate-800 ${loading ? '' : 'invisible'}`}><div className="h-full w-1/3 animate-pulse bg-cyan-400" /></div>

      <div className="card mt-2 overflow-x-auto !p-2">
        <table className="w-full text-left text-sm">
          <thead>
            <tr className="border-b border-slate-800">
              <th className="th">Title</th><th className="th">Topics</th><th className="th text-right">Rating</th><th className="th">Source</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800">
            {data?.items.map((p) => (
              <tr key={p.id} className="align-top">
                <td className="px-4 py-3">
                  <Link to={`/problems/${p.id}`} className="font-medium text-slate-100 hover:text-cyan-300">{p.title}</Link>
                  <p className="mt-0.5 text-xs text-slate-400">
                    {p.year ? `${p.year}` : ''}{p.hasEditorial ? `${p.year ? ' · ' : ''}has editorial` : ''}
                  </p>
                </td>
                <td className="px-4 py-3">
                  <div className="flex flex-wrap gap-1">
                    {p.tags.map((t) => (
                      <button key={t} type="button" onClick={() => set('tag', t)} className="chip hover:border-cyan-500/60 hover:text-cyan-300">{t}</button>
                    ))}
                  </div>
                </td>
                <td className={`px-4 py-3 text-right font-mono tabular-nums ${ratingColor(p.rating)}`}>{p.rating ?? '—'}</td>
                <td className="px-4 py-3"><span className="chip">{p.source}</span></td>
              </tr>
            ))}
            {data?.items.length === 0 && <tr><td colSpan={4} className="p-6 text-sm text-slate-400">No problems match these filters.</td></tr>}
          </tbody>
        </table>
      </div>

      <nav aria-label="Pages" className="mt-4 flex flex-wrap items-center justify-between gap-3 text-sm">
        <span className="text-slate-400">Page {page} of {pages}</span>
        <div className="flex gap-2">
          <button type="button" className={button} disabled={page <= 1} onClick={() => { set('page', ''); window.scrollTo({ top: 0 }) }}>« First</button>
          <button type="button" className={button} disabled={page <= 1} onClick={() => { set('page', String(page - 1)); window.scrollTo({ top: 0 }) }}>Previous</button>
          <button type="button" className={button} disabled={page >= pages} onClick={() => { set('page', String(page + 1)); window.scrollTo({ top: 0 }) }}>Next</button>
          <button type="button" className={button} disabled={page >= pages} onClick={() => { set('page', String(pages)); window.scrollTo({ top: 0 }) }}>Last »</button>
        </div>
      </nav>
    </>
  )
}
