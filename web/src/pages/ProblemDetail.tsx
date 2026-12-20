import { useMemo, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api } from '../api'
import { useAuth } from '../auth'
import CodeIde from '../components/CodeIde'
import SafeMarkdown from '../components/SafeMarkdown'
import SolveButton from '../components/SolveButton'
import StatementView from '../components/StatementView'
import { extractSamples } from '../lib/statement'
import { useFetch } from '../useFetch'
import type { Problem } from './Problems'

type Editorial = { id: number; markdown: string; authorId: string | null; author: string | null; createdAt: string }

const button = 'btn btn-sm'

function Rendered({ source }: { source: string }) {
  return <SafeMarkdown source={source} />
}

function Editor({ initial, submit, onSave, onCancel }: {
  initial: string; submit: string; onSave: (markdown: string) => Promise<void>; onCancel?: () => void
}) {
  const [text, setText] = useState(initial)
  const [preview, setPreview] = useState(false)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function save() {
    setBusy(true)
    setError('')
    try {
      await onSave(text)
      if (!onCancel) setText('')
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="space-y-2">
      {preview ? (
        <div className="min-h-40 rounded-xl border border-slate-700 p-3"><Rendered source={text || '*Nothing to preview.*'} /></div>
      ) : (
        <textarea aria-label="Editorial (Markdown)" value={text} onChange={(e) => setText(e.target.value)} rows={10} maxLength={50000}
          placeholder="## Idea&#10;Explain the approach, complexity and code."
          className="field w-full p-3 font-mono" />
      )}
      <div className="flex gap-2">
        <button type="button" className={button} disabled={busy || text.trim().length < 20} onClick={save}>{submit}</button>
        <button type="button" className={button} onClick={() => setPreview(!preview)}>{preview ? 'Edit' : 'Preview'}</button>
        {onCancel && <button type="button" className={button} onClick={onCancel}>Cancel</button>}
      </div>
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
    </div>
  )
}

export default function ProblemDetail() {
  const { id } = useParams()
  const { user } = useAuth()
  const problem = useFetch<Problem>(`/api/problems/${Number(id)}`)
  const editorials = useFetch<Editorial[]>(`/api/problems/${Number(id)}/editorials`)
  const [editing, setEditing] = useState<number | null>(null)
  const statement = useFetch<{ html: string; url: string }>(`/api/problems/${Number(id)}/statement`)
  const samples = useMemo(() => (statement.data ? extractSamples(statement.data.html) : []), [statement.data])

  if (problem.error) return <p className="text-slate-400">Problem not found. <Link className="link" to="/problems">Back to the library</Link></p>
  if (problem.loading || !problem.data) return <p className="text-slate-400">Loading…</p>

  const p = problem.data
  const isCoach = user?.roles.some((r) => r === 'Coach' || r === 'Admin')

  async function remove(editorialId: number) {
    if (!confirm('Delete this editorial?')) return
    await api.delete(`/api/editorials/${editorialId}`).catch((e: Error) => alert(e.message))
    editorials.reload()
  }

  return (
    <>
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0">
          <h1 className="page-title">{p.title}</h1>
          <p className="page-sub">
            <Link to="/problems" className="hover:text-cyan-300">Problems</Link> / {p.title}
          </p>
          <div className="mt-3 flex flex-wrap gap-2">
            <span className={`chip chip-accent ${p.rating ? '' : '!border-slate-700 !text-slate-400'}`}>{p.rating ? `Rating ${p.rating}` : 'Unrated'}</span>
            {p.tags.map((t) => <span key={t} className="chip">{t}</span>)}
            <span className="chip">{p.source}{p.year ? ` · ${p.year}` : ''}</span>
          </div>
        </div>
        {p.statementUrl && (
          <a href={p.statementUrl} target="_blank" rel="noopener noreferrer" className="btn btn-sm">Open on {p.source} ↗</a>
        )}
      </div>
      <section aria-label="Stuck?" className="mt-5 flex flex-wrap items-center gap-3 rounded-2xl border border-amber-400/40 bg-slate-900 p-4">
        <h2 className="mr-2 font-display text-lg font-semibold">Stuck?</h2>
        <Link to="/understand" className="btn btn-primary">Understand this problem</Link>
        <SolveButton problemId={p.id} />
      </section>

      <div className="mt-6 grid gap-6 xl:grid-cols-2">
        <section aria-label="Problem statement" className="min-w-0 rounded-2xl border border-slate-800 bg-slate-900 p-5">
          {statement.loading && (
            <div role="status" className="space-y-3" aria-label="Loading the statement">
              <div className="h-5 w-2/3 animate-pulse rounded bg-slate-800" />
              <div className="h-4 w-full animate-pulse rounded bg-slate-800" />
              <div className="h-4 w-5/6 animate-pulse rounded bg-slate-800" />
              <div className="h-4 w-4/6 animate-pulse rounded bg-slate-800" />
            </div>
          )}
          {statement.data && <StatementView html={statement.data.html} />}
          {statement.error && !statement.loading && (
            <div role="status" className="space-y-2 text-sm text-slate-300">
              <p>The statement could not be loaded inside the site right now ({p.source} did not answer or blocked the request).</p>
              <p className="text-slate-400">You can still write and run code on the right. The original page is here: <a className="link" href={p.statementUrl} target="_blank" rel="noopener noreferrer">{p.source}</a>.</p>
              <button type="button" className={button} onClick={statement.reload}>Try again</button>
            </div>
          )}
        </section>
        <div className="min-w-0 xl:sticky xl:top-4 xl:self-start">
          <CodeIde storageKey={`problem-${p.id}`} samples={samples} height={440} />
        </div>
      </div>

      <h2 className="mt-10 font-display text-xl font-semibold">Editorials</h2>
      {editorials.data?.length === 0 && <p className="mt-2 text-sm text-slate-400">No editorial yet.</p>}
      {editorials.data?.map((e) => (
        <article key={e.id} className="card mt-4">
          <p className="mb-3 text-xs text-slate-400">By {e.author ?? 'a former coach'} · {new Date(e.createdAt).toLocaleDateString()}</p>
          {editing === e.id ? (
            <Editor initial={e.markdown} submit="Save" onCancel={() => setEditing(null)} onSave={async (markdown) => {
              await api.put(`/api/editorials/${e.id}`, { markdown })
              setEditing(null)
              editorials.reload()
            }} />
          ) : (
            <>
              <Rendered source={e.markdown} />
              {user && (e.authorId === user.id || user.roles.includes('Admin')) && isCoach && (
                <div className="mt-3 flex gap-2">
                  <button type="button" className={button} onClick={() => setEditing(e.id)}>Edit</button>
                  <button type="button" className={button} onClick={() => remove(e.id)}>Delete</button>
                </div>
              )}
            </>
          )}
        </article>
      ))}

      {isCoach && (
        <section className="mt-8">
          <h2 className="mb-2 font-display text-xl font-semibold">Write an editorial</h2>
          <Editor key={p.id} initial="" submit="Publish" onSave={async (markdown) => {
            await api.post(`/api/problems/${p.id}/editorials`, { markdown })
            editorials.reload()
            problem.reload()
          }} />
        </section>
      )}
    </>
  )
}
