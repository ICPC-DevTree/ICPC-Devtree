import { HubConnectionBuilder, HubConnectionState } from '@microsoft/signalr'
import { useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { api } from '../api'
import { useAuth } from '../auth'
import ArenaStatementCard from '../components/ArenaStatementCard'
import CodeIde from '../components/CodeIde'
import type { Lang } from '../lib/ideData'
import { composeStatement, MAX_STATEMENT, type ProblemDraft } from '../lib/problemImport'
import { useFetch } from '../useFetch'

type State = 'upcoming' | 'running' | 'frozen' | 'ended'
type ContestView = { id: number; title: string; startsAt: string; endsAt: string; freezesAt: string; state: State }
type ProblemRow = { label: string; title: string; timeLimitMs: number; memoryLimitMb: number }
type ContestPage = { contest: ContestView; canSubmit: boolean; problems: ProblemRow[] }
type Statement = { label: string; title: string; timeLimitMs: number; memoryLimitMb: number; statement: string; samples: { input: string; output: string }[]; languages: string[] }
type Mine = { id: number; label: string; language: string; verdict: string; seconds: number | null; detail: string | null; at: string }
type Cell = { label: string; state: 'solved' | 'failed' | 'pending' | 'none'; tries: number; minute: number | null }
type Board = { frozen: boolean; problems: string[]; rows: { rank: number; name: string; solved: number; penalty: number; cells: Cell[] }[] }

const card = 'rounded-xl border border-slate-800 bg-slate-900/70 p-4 shadow-lg shadow-black/20'
const button = 'rounded-md border border-slate-700 px-3 py-1.5 text-sm transition hover:border-cyan-500 hover:text-cyan-200 disabled:opacity-40'
const input = 'rounded-md border border-slate-700 bg-slate-950 px-3 py-1.5 text-sm focus:border-cyan-400 focus:outline-none'
const fmt = (s: string) => new Date(s).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })

const stateInfo: Record<State, { text: string; cls: string }> = {
  upcoming: { text: 'Upcoming', cls: 'bg-sky-500/15 text-sky-300 ring-sky-500/40' },
  running: { text: 'Live', cls: 'bg-emerald-500/15 text-emerald-300 ring-emerald-500/40' },
  frozen: { text: 'Frozen', cls: 'bg-amber-500/15 text-amber-300 ring-amber-500/40' },
  ended: { text: 'Ended', cls: 'bg-slate-500/15 text-slate-300 ring-slate-500/40' },
}

// The page works out the state itself every second, so it changes exactly when the contest starts, freezes or ends.
export function deriveState(c: Pick<ContestView, 'startsAt' | 'endsAt' | 'freezesAt'>, now: number): State {
  const start = Date.parse(c.startsAt), end = Date.parse(c.endsAt), freeze = Date.parse(c.freezesAt)
  return now < start ? 'upcoming' : now >= end ? 'ended' : now >= freeze && freeze < end ? 'frozen' : 'running'
}

export function formatDuration(ms: number): string {
  const total = Math.max(0, Math.floor(ms / 1000))
  const d = Math.floor(total / 86400), h = Math.floor((total % 86400) / 3600), m = Math.floor((total % 3600) / 60), s = total % 60
  const hms = [h, m, s].map((n) => String(n).padStart(2, '0')).join(':')
  return d > 0 ? `${d}d ${hms}` : hms
}

function useNow(ms = 1000) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => { const t = window.setInterval(() => setNow(Date.now()), ms); return () => window.clearInterval(t) }, [ms])
  return now
}

function Badge({ state }: { state: State }) {
  const i = stateInfo[state]
  return (
    <span className={`inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-xs font-semibold ring-1 ${i.cls}`}>
      {state === 'running' && <span className="relative flex h-2 w-2"><span className="absolute inline-flex h-full w-full animate-ping rounded-full bg-emerald-400 opacity-75" /><span className="relative inline-flex h-2 w-2 rounded-full bg-emerald-400" /></span>}
      {i.text}
    </span>
  )
}

function Progress({ c, now }: { c: ContestView; now: number }) {
  const start = Date.parse(c.startsAt), end = Date.parse(c.endsAt)
  const pct = Math.min(100, Math.max(0, ((now - start) / (end - start)) * 100))
  return (
    <div className="h-1.5 overflow-hidden rounded-full bg-slate-800" role="progressbar" aria-valuenow={Math.round(pct)} aria-valuemin={0} aria-valuemax={100} aria-label="Contest progress">
      <div className="h-full rounded-full bg-gradient-to-r from-cyan-400 to-emerald-400 transition-all" style={{ width: `${pct}%` }} />
    </div>
  )
}

function clock(c: ContestView, now: number): string {
  const s = deriveState(c, now)
  if (s === 'upcoming') return `Starts in ${formatDuration(Date.parse(c.startsAt) - now)}`
  if (s === 'running') return Date.parse(c.freezesAt) < Date.parse(c.endsAt) ? `Freezes in ${formatDuration(Date.parse(c.freezesAt) - now)}` : `Ends in ${formatDuration(Date.parse(c.endsAt) - now)}`
  if (s === 'frozen') return `Ends in ${formatDuration(Date.parse(c.endsAt) - now)}`
  return 'Finished'
}

const pad = (n: number) => String(n).padStart(2, '0')
const toLocalInput = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
function defaultTimes() {
  const start = new Date(Date.now() + 60 * 60 * 1000)
  start.setMinutes(Math.ceil(start.getMinutes() / 5) * 5, 0, 0)
  return { start: toLocalInput(start), end: toLocalInput(new Date(start.getTime() + 3 * 60 * 60 * 1000)) }
}

export function ArenaList() {
  const { user } = useAuth()
  const staff = !!user?.roles.some((r) => r === 'Coach' || r === 'Admin')
  const { data, error, loading, reload } = useFetch<{ contests: ContestView[] }>('/api/contests')
  const navigate = useNavigate()
  const now = useNow()
  const [title, setTitle] = useState('')
  const [{ start, end }, setTimes] = useState(defaultTimes)
  const [message, setMessage] = useState('')

  useEffect(() => { const t = window.setInterval(reload, 30000); return () => window.clearInterval(t) }, [reload])

  async function create(e: React.FormEvent) {
    e.preventDefault()
    setMessage('')
    try {
      const r = await api.post<{ id: number }>('/api/contests', { title, startsAt: new Date(start).toISOString(), endsAt: new Date(end).toISOString() })
      reload(); navigate(`/arena/${r.id}`)
    } catch (err) { setMessage((err as Error).message) }
  }

  const order: Record<State, number> = { running: 0, frozen: 0, upcoming: 1, ended: 2 }
  const contests = [...(data?.contests ?? [])].sort((a, b) => order[deriveState(a, now)] - order[deriveState(b, now)] || Date.parse(b.startsAt) - Date.parse(a.startsAt))

  return (
    <div className="space-y-6">
      <div className="relative overflow-hidden rounded-2xl border border-slate-800 bg-gradient-to-br from-slate-900 via-slate-900 to-cyan-950/60 p-6">
        <div className="pointer-events-none absolute -right-10 -top-10 h-48 w-48 rounded-full bg-cyan-500/10 blur-3xl" />
        <h1 className="text-3xl font-bold tracking-tight">Contest Arena</h1>
        <p className="mt-1 max-w-xl text-sm text-slate-400">Compete in ICPC-style contests: write code in the browser, run it on your own input, submit, and watch the live standings.</p>
      </div>
      {loading && !data && <p role="status" className="text-slate-400">Loading…</p>}
      {error && <p role="alert" className="text-red-400">{error}</p>}
      <ul className="grid gap-4 md:grid-cols-2">
        {contests.map((c) => {
          const s = deriveState(c, now)
          return (
            <li key={c.id}>
              <Link to={`/arena/${c.id}`} className={`${card} group block space-y-3 transition hover:-translate-y-0.5 hover:border-cyan-500/60`}>
                <div className="flex items-start justify-between gap-3">
                  <h2 className="text-lg font-semibold text-slate-100 group-hover:text-cyan-200">{c.title}</h2>
                  <Badge state={s} />
                </div>
                <p className="text-xs text-slate-400">{fmt(c.startsAt)} → {fmt(c.endsAt)}</p>
                <Progress c={c} now={now} />
                <p className="text-sm font-medium text-slate-300 tabular-nums">{clock(c, now)}</p>
              </Link>
            </li>
          )
        })}
      </ul>
      {data?.contests.length === 0 && <p className="text-slate-400">No contests yet.{staff ? ' Create the first one below.' : ''}</p>}
      {staff && (
        <form onSubmit={create} className={`${card} flex flex-wrap items-end gap-3`}>
          <h2 className="w-full text-lg font-semibold">Create a contest</h2>
          <label className="text-sm">Title<br /><input className={input} value={title} required minLength={3} maxLength={150} onChange={(e) => setTitle(e.target.value)} /></label>
          <label className="text-sm">Starts<br /><input className={input} type="datetime-local" value={start} required onChange={(e) => setTimes((t) => ({ ...t, start: e.target.value }))} /></label>
          <label className="text-sm">Ends<br /><input className={input} type="datetime-local" value={end} required onChange={(e) => setTimes((t) => ({ ...t, end: e.target.value }))} /></label>
          <button className="rounded-md bg-cyan-500 px-4 py-1.5 text-sm font-semibold text-slate-950 hover:bg-cyan-400" type="submit">Create contest</button>
          <p className="w-full text-xs text-slate-400">Start is set one hour ahead so you have time to add problems: they can only be added before the start. The scoreboard freezes for the last hour of contests longer than 2 hours.</p>
          {message && <p role="alert" className="w-full text-red-400">{message}</p>}
        </form>
      )}
    </div>
  )
}

function useBoard(id: string, enabled: boolean, liveView: boolean, onChange: () => void) {
  const { data, reload } = useFetch<Board>(enabled ? `/api/contests/${id}/scoreboard${liveView ? '?live=true' : ''}` : null)
  const reloadRef = useRef(reload); reloadRef.current = reload
  const changeRef = useRef(onChange); changeRef.current = onChange
  const [live, setLive] = useState(false)

  useEffect(() => {
    if (!enabled) return
    let connected = false
    const markLive = (v: boolean) => { connected = v; setLive(v) }
    // The hub only says "the board you are looking at changed": the board itself is fetched here (and the server answers
    // with an empty 304 when this browser already holds the current one).
    const onPush = () => { reloadRef.current(); changeRef.current() }
    const connection = new HubConnectionBuilder().withUrl('/hubs/scoreboard').withAutomaticReconnect().build()
    connection.on('changed', onPush)
    // Staff looking past the freeze follow the live board; everybody else follows the public one.
    const join = () => connection.invoke(liveView ? 'JoinLive' : 'Join', Number(id)).then(() => { markLive(true); reloadRef.current() }).catch(() => markLive(false))
    connection.onreconnecting(() => markLive(false))
    connection.onreconnected(() => { join() })
    connection.start().then(join).catch(() => markLive(false))
    // The push is a convenience; polling keeps the board right if it is blocked or drops. While the push works,
    // polling only is a slow safety net instead of a request from every viewer every 10 seconds.
    let ticks = 0
    const poll = window.setInterval(() => { if (!connected || ++ticks % 6 === 0) reloadRef.current() }, 10000)
    return () => { window.clearInterval(poll); if (connection.state !== HubConnectionState.Disconnected) connection.stop() }
  }, [id, enabled, liveView])

  return { board: data, live }
}

const medal = (rank: number) => (rank === 1 ? '🥇' : rank === 2 ? '🥈' : rank === 3 ? '🥉' : rank)

function Scoreboard({ board, live, staff, liveView, setLiveView }: { board?: Board; live: boolean; staff: boolean; liveView: boolean; setLiveView: (v: boolean) => void }) {
  if (!board) return <p role="status" className="text-slate-400">Loading the standings…</p>
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-3 text-xs text-slate-400">
        <span className="inline-flex items-center gap-1.5"><span className={`h-2 w-2 rounded-full ${live ? 'bg-emerald-400' : 'bg-slate-500'}`} />{live ? 'Live: updates appear as runs are judged.' : 'Refreshing every 10 seconds.'}</span>
        {staff && <label className="inline-flex items-center gap-1.5"><input type="checkbox" checked={liveView} onChange={(e) => setLiveView(e.target.checked)} />Show the real standings (ignore the freeze)</label>}
      </div>
      {board.frozen && <p role="status" className="rounded-lg border border-amber-500/40 bg-amber-500/10 p-3 text-sm text-amber-200">❄ The scoreboard is frozen. Runs sent after the freeze show as “?” until the contest ends.</p>}
      <div className="overflow-x-auto rounded-xl border border-slate-800">
        <table className="w-full text-left text-sm">
          <thead className="bg-slate-900 text-xs uppercase tracking-wide text-slate-400">
            <tr><th className="px-3 py-2">#</th><th className="px-3">Team</th><th className="px-3 text-center">Solved</th><th className="px-3 text-center">Penalty</th>{board.problems.map((p) => <th key={p} className="px-2 text-center">{p}</th>)}</tr>
          </thead>
          <tbody>
            {board.rows.map((r) => (
              <tr key={r.name} className={`border-t border-slate-800 ${r.rank <= 3 && r.solved > 0 ? 'bg-amber-400/5' : ''}`}>
                <td className="px-3 py-2 text-base">{medal(r.rank)}</td>
                <td className="px-3 font-medium text-slate-100">{r.name}</td>
                <td className="px-3 text-center font-semibold tabular-nums">{r.solved}</td>
                <td className="px-3 text-center tabular-nums text-slate-400">{r.penalty}</td>
                {r.cells.map((c) => (
                  <td key={c.label} className="px-1.5 py-1.5 text-center">
                    <span className={`inline-flex min-w-14 flex-col items-center rounded-md px-2 py-1 text-xs font-semibold tabular-nums ${
                      c.state === 'solved' ? 'bg-emerald-500/20 text-emerald-200 ring-1 ring-emerald-500/40'
                        : c.state === 'failed' ? 'bg-rose-500/15 text-rose-300 ring-1 ring-rose-500/30'
                          : c.state === 'pending' ? 'bg-amber-500/15 text-amber-200 ring-1 ring-amber-500/30'
                            : 'text-slate-600'}`}>
                      {c.state === 'solved' ? <>✓ {c.tries > 1 ? `+${c.tries - 1}` : ''}<span className="text-[10px] font-normal opacity-80">{c.minute}′</span></>
                        : c.state === 'failed' ? `−${c.tries}` : c.state === 'pending' ? `? ${c.tries}` : '·'}
                    </span>
                  </td>
                ))}
              </tr>
            ))}
            {board.rows.length === 0 && <tr><td colSpan={4 + board.problems.length} className="px-3 py-6 text-center text-slate-400">No submissions yet. Be the first!</td></tr>}
          </tbody>
        </table>
      </div>
    </div>
  )
}

function AddProblem({ id, onDone }: { id: string; onDone: () => void }) {
  const blank = { label: 'A', title: '', statement: '', timeLimitMs: 2000, memoryLimitMb: 256 }
  const [f, setF] = useState(blank)
  const [tests, setTests] = useState([{ input: '', expectedOutput: '', isSample: true }, { input: '', expectedOutput: '', isSample: false }])
  const [message, setMessage] = useState('')
  // Import is optional: with no draft the form is exactly the manual one.
  const [source, setSource] = useState('')
  const [importing, setImporting] = useState(false)
  const [importError, setImportError] = useState('')
  const [draft, setDraft] = useState<ProblemDraft | null>(null)
  const [parts, setParts] = useState({ inputDescription: '', outputDescription: '', constraints: '' })
  const [meta, setMeta] = useState({ rating: '', tags: '' })
  const setTest = (i: number, patch: Partial<(typeof tests)[number]>) => setTests((t) => t.map((x, k) => (k === i ? { ...x, ...patch } : x)))

  async function importProblem(e: React.FormEvent) {
    e.preventDefault(); setImportError(''); setImporting(true)
    try {
      const d = await api.post<ProblemDraft>('/api/problem-import/preview', { input: source })
      setDraft(d)
      setF((x) => ({ ...x, title: d.title, statement: d.statement, timeLimitMs: d.timeLimitMs ?? x.timeLimitMs, memoryLimitMb: d.memoryLimitMb ?? x.memoryLimitMb }))
      setParts({ inputDescription: d.inputDescription, outputDescription: d.outputDescription, constraints: d.constraints })
      setMeta({ rating: d.rating?.toString() ?? '', tags: d.tags.join(', ') })
      // Samples first, then one empty hidden test for the coach to fill in.
      setTests([...d.samples.map((s) => ({ input: s.input, expectedOutput: s.output, isSample: true })), { input: '', expectedOutput: '', isSample: false }])
    } catch (err) { setImportError((err as Error).message) } finally { setImporting(false) }
  }

  const tags = meta.tags.split(',').map((t) => t.trim()).filter(Boolean)
  const full = composeStatement({ ...f, ...parts, url: draft?.url, platform: draft?.platform })

  async function save(e: React.FormEvent) {
    e.preventDefault(); setMessage('')
    if (full.length > MAX_STATEMENT) { setMessage(`The statement is too long (${full.length} of ${MAX_STATEMENT} characters).`); return }
    const origin = draft ? { platform: draft.platform, url: draft.url, rating: meta.rating ? Number(meta.rating) : null, tags } : undefined
    try {
      await api.post(`/api/contests/${id}/problems`, { ...f, statement: full, tests, import: origin })
      setMessage('Added.'); setDraft(null); setSource(''); setF(blank); setParts({ inputDescription: '', outputDescription: '', constraints: '' }); onDone()
    } catch (err) { setMessage((err as Error).message) }
  }
  return (
    <>
    <form onSubmit={importProblem} className={`${card} mb-3 space-y-2`}>
      <h3 className="font-medium">Import a problem (optional)</h3>
      <div className="flex flex-wrap items-end gap-3">
        <label className="grow text-sm">Problem URL or ID<br /><input className={`${input} w-full`} value={source} maxLength={300} placeholder="https://codeforces.com/problemset/problem/4/A  or  4A" onChange={(e) => setSource(e.target.value)} /></label>
        <button type="submit" className={button} disabled={importing || !source.trim()}>{importing ? 'Importing…' : 'Import'}</button>
      </div>
      <p className="text-xs text-slate-400">Supported: Codeforces (official API: title, tags, rating). Anything the platform does not publish is left empty for you to fill in. Or skip this and fill in the form below by hand.</p>
      {importError && <p role="alert" className="text-sm text-rose-300">{importError}</p>}
    </form>
    <form onSubmit={save} className={`${card} space-y-2`}>
      <h3 className="font-medium">Add a problem</h3>
      {draft && (
        <div className="space-y-2 rounded-lg border border-slate-700 p-3">
          <div className="flex flex-wrap items-center gap-2">
            <span className="chip chip-accent">{meta.rating ? `Rating ${meta.rating}` : 'Unrated'}</span>
            {tags.map((t) => <span key={t} className="chip">{t}</span>)}
            <span className="chip">{draft.platform}</span>
            <a href={draft.url} target="_blank" rel="noopener noreferrer" className="btn btn-sm ml-auto">Open on {draft.platform} ↗</a>
          </div>
          {draft.missing.length > 0 && <p role="status" className="text-sm text-amber-300">Not provided by {draft.platform}, please fill in: {draft.missing.join(', ')}.</p>}
          <div className="flex flex-wrap gap-3">
            <label className="text-sm">Rating<br /><input className={`${input} w-24`} type="number" min={0} max={5000} value={meta.rating} onChange={(e) => setMeta({ ...meta, rating: e.target.value })} /></label>
            <label className="grow text-sm">Tags (comma separated)<br /><input className={`${input} w-full`} value={meta.tags} onChange={(e) => setMeta({ ...meta, tags: e.target.value })} /></label>
          </div>
        </div>
      )}
      <div className="flex flex-wrap gap-3">
        <label className="text-sm">Label<br /><input className={`${input} w-16`} value={f.label} pattern="[A-Z][0-9]?" required onChange={(e) => setF({ ...f, label: e.target.value.toUpperCase() })} /></label>
        <label className="text-sm">Title<br /><input className={input} value={f.title} required maxLength={120} onChange={(e) => setF({ ...f, title: e.target.value })} /></label>
        <label className="text-sm">Time limit (ms)<br /><input className={`${input} w-28`} type="number" min={500} max={10000} value={f.timeLimitMs} onChange={(e) => setF({ ...f, timeLimitMs: Number(e.target.value) })} /></label>
        <label className="text-sm">Memory (MB)<br /><input className={`${input} w-24`} type="number" min={16} max={512} value={f.memoryLimitMb} onChange={(e) => setF({ ...f, memoryLimitMb: Number(e.target.value) })} /></label>
      </div>
      <label className="block text-sm">Statement (Markdown)<br /><textarea className={`${input} h-32 w-full`} value={f.statement} required={!draft} maxLength={MAX_STATEMENT} onChange={(e) => setF({ ...f, statement: e.target.value })} /></label>
      {draft && (['inputDescription', 'outputDescription', 'constraints'] as const).map((k) => (
        <label key={k} className="block text-sm">{k === 'inputDescription' ? 'Input' : k === 'outputDescription' ? 'Output' : 'Constraints'} (Markdown)<br />
          <textarea className={`${input} h-20 w-full`} value={parts[k]} maxLength={5000} onChange={(e) => setParts({ ...parts, [k]: e.target.value })} /></label>
      ))}
      {tests.map((t, i) => (
        <div key={i} className="grid gap-2 sm:grid-cols-2">
          <label className="text-sm">Test {i + 1} input<br /><textarea className={`${input} h-16 w-full font-mono`} value={t.input} onChange={(e) => setTest(i, { input: e.target.value })} /></label>
          <label className="text-sm">Expected output<br /><textarea className={`${input} h-16 w-full font-mono`} value={t.expectedOutput} onChange={(e) => setTest(i, { expectedOutput: e.target.value })} /></label>
          <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={t.isSample} onChange={(e) => setTest(i, { isSample: e.target.checked })} />Sample (shown to contestants)</label>
        </div>
      ))}
      {draft && f.title && full.trim() && (
        <div>
          <div className="mb-1 text-sm text-slate-300">Preview (as contestants will see it)</div>
          <ArenaStatementCard data={{ label: f.label, title: f.title, timeLimitMs: f.timeLimitMs, memoryLimitMb: f.memoryLimitMb, statement: full, samples: tests.filter((t) => t.isSample).map((t) => ({ input: t.input, output: t.expectedOutput })) }} />
        </div>
      )}
      <div className="flex items-center gap-3">
        <button type="button" className={button} onClick={() => setTests([...tests, { input: '', expectedOutput: '', isSample: false }])}>Add test</button>
        <button type="submit" className={button}>Save problem</button>
        {draft && <button type="button" className={button} onClick={() => { setDraft(null); setParts({ inputDescription: '', outputDescription: '', constraints: '' }) }}>Discard import</button>}
        <span role="status" className="text-sm text-slate-300">{message}</span>
      </div>
    </form>
    </>
  )
}


function Confetti() {
  const pieces = Array.from({ length: 28 }, (_, i) => i)
  return (
    <div aria-hidden className="pointer-events-none fixed inset-0 z-50 overflow-hidden">
      {pieces.map((i) => (
        <span key={i} className="confetti" style={{ left: `${(i * 37) % 100}%`, animationDelay: `${(i % 7) * 0.12}s`, animationDuration: `${2.2 + (i % 5) * 0.3}s` }}>{['🎉', '✨', '🎊', '⭐'][i % 4]}</span>
      ))}
      <div className="absolute inset-x-0 top-1/3 text-center text-4xl font-bold text-emerald-300 drop-shadow-lg animate-bounce">Accepted! 🎉</div>
    </div>
  )
}

const verdictLook = (v: string) =>
  v === 'Accepted' ? { label: '✓ Accepted', cls: 'bg-emerald-500/15 text-emerald-300 ring-emerald-500/40' }
    : v === 'Pending' ? { label: '⏳ Judging…', cls: 'bg-amber-500/15 text-amber-300 ring-amber-500/40 animate-pulse' }
      : v === 'Other' ? { label: '⚙ Judge error (not counted)', cls: 'bg-slate-500/15 text-slate-300 ring-slate-500/40' }
        : { label: `✗ ${v.replace(/([a-z])([A-Z])/g, '$1 $2')}`, cls: 'bg-rose-500/15 text-rose-300 ring-rose-500/40' }


export function ContestPage() {
  const { id = '' } = useParams()
  const { user } = useAuth()
  const navigate = useNavigate()
  const staff = !!user?.roles.some((r) => r === 'Coach' || r === 'Admin')
  const { data, error, reload } = useFetch<ContestPage>(`/api/contests/${id}`)
  const mine = useFetch<Mine[]>(`/api/contests/${id}/submissions/mine`)
  const [tab, setTab] = useState<'problems' | 'mine' | 'board' | 'manage'>('problems')
  const [label, setLabel] = useState('')
  const [note, setNote] = useState('')
  const [liveView, setLiveView] = useState(false)
  const [celebrate, setCelebrate] = useState(false)
  const { board, live } = useBoard(id, !!data, liveView, () => { mine.reload() })
  const now = useNow()
  const current = label || data?.problems[0]?.label || ''
  const statement = useFetch<Statement>(current ? `/api/contests/${id}/problems/${current}` : null)
  const mineReload = mine.reload

  // While any run is waiting for a verdict, look again soon (the hub also pings when a run is judged).
  const waiting = mine.data?.some((m) => m.verdict === 'Pending')
  useEffect(() => { if (!waiting) return; const t = window.setInterval(mineReload, 2000); return () => window.clearInterval(t) }, [waiting, mineReload])

  // Fresh data at the moments that matter (start: problems appear; end: submissions close) and every 30 seconds otherwise.
  const derived = data ? deriveState(data.contest, now) : null
  const serverState = data?.contest.state
  useEffect(() => { if (derived && serverState && derived !== serverState) { reload(); mine.reload() } }, [derived, serverState]) // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { const t = window.setInterval(reload, 30000); return () => window.clearInterval(t) }, [reload])

  // A little celebration when a run turns into Accepted.
  const accepted = mine.data?.filter((m) => m.verdict === 'Accepted').length ?? 0
  const prevAccepted = useRef<number | null>(null)
  useEffect(() => {
    if (!mine.data) return
    if (prevAccepted.current !== null && accepted > prevAccepted.current) { setCelebrate(true); const t = window.setTimeout(() => setCelebrate(false), 3500); prevAccepted.current = accepted; return () => window.clearTimeout(t) }
    prevAccepted.current = accepted
  }, [accepted, mine.data])

  if (error) return <p role="alert" className="text-red-400">{error}</p>
  if (!data) return <p role="status" className="text-slate-400">Loading…</p>
  const c = data.contest
  const state = derived ?? c.state
  const solved = new Set(mine.data?.filter((m) => m.verdict === 'Accepted').map((m) => m.label))
  const canSubmit = data.canSubmit && (state === 'running' || state === 'frozen' || staff)

  async function rejudge() {
    try { setNote(`Re-queued ${(await api.post<{ requeued: number }>(`/api/contests/${id}/rejudge`)).requeued} runs.`) } catch (e) { setNote((e as Error).message) }
  }
  async function remove() {
    if (!window.confirm(`Delete "${c.title}" with all its runs?`)) return
    try { await api.delete(`/api/contests/${id}`); navigate('/arena') } catch (e) { setNote((e as Error).message) }
  }

  const tabs: [typeof tab, string][] = [['problems', 'Problems'], ['mine', `My runs${mine.data?.length ? ` (${mine.data.length})` : ''}`], ['board', 'Scoreboard'], ...(staff ? [['manage', 'Manage'] as [typeof tab, string]] : [])]

  return (
    <div className="space-y-5">
      {celebrate && <Confetti />}
      <div className="overflow-hidden rounded-2xl border border-slate-800 bg-gradient-to-br from-slate-900 via-slate-900 to-cyan-950/50 p-5">
        <Link to="/arena" className="text-xs text-cyan-400 hover:underline">← All contests</Link>
        <div className="mt-2 flex flex-wrap items-center justify-between gap-3">
          <div className="space-y-1">
            <h1 className="text-2xl font-bold tracking-tight">{c.title}</h1>
            <p className="text-xs text-slate-400">{fmt(c.startsAt)} → {fmt(c.endsAt)}{c.freezesAt !== c.endsAt && <> · freeze at {fmt(c.freezesAt)}</>}</p>
          </div>
          <div className="text-right">
            <Badge state={state} />
            <p className="mt-1 text-xl font-semibold tabular-nums text-slate-100" aria-live="off">{clock(c, now)}</p>
          </div>
        </div>
        <div className="mt-4"><Progress c={c} now={now} /></div>
      </div>

      <div role="tablist" className="flex flex-wrap gap-2">
        {tabs.map(([k, t]) => (
          <button key={k} role="tab" aria-selected={tab === k} onClick={() => setTab(k)}
            className={`rounded-full border px-4 py-1.5 text-sm font-medium transition ${tab === k ? 'border-cyan-500 bg-cyan-500/10 text-cyan-200' : 'border-slate-700 text-slate-300 hover:border-slate-500'}`}>{t}</button>
        ))}
      </div>

      {tab === 'problems' && (
        <div className="space-y-4">
          {data.problems.length === 0 && (
            <div className={`${card} text-center`}>
              {state === 'upcoming'
                ? <><p className="text-lg font-semibold">Problems unlock when the contest starts</p><p className="mt-1 text-3xl font-bold tabular-nums text-cyan-300">{formatDuration(Date.parse(c.startsAt) - now)}</p></>
                : <p className="text-slate-400">No problems in this contest.</p>}
            </div>
          )}
          {data.problems.length > 0 && (
            <div className="flex flex-wrap gap-2" role="group" aria-label="Problems">
              {data.problems.map((p) => (
                <button key={p.label} aria-pressed={current === p.label} onClick={() => setLabel(p.label)}
                  className={`flex items-center gap-2 rounded-lg border px-4 py-2 text-sm font-semibold transition ${current === p.label ? 'border-cyan-500 bg-cyan-500/10 text-cyan-200' : 'border-slate-700 hover:border-slate-500'}`}>
                  {p.label}{solved.has(p.label) && <span className="text-emerald-400" title="Solved">✓</span>}
                  <span className="hidden max-w-40 truncate text-xs font-normal text-slate-400 sm:inline">{p.title}</span>
                </button>
              ))}
            </div>
          )}
          {statement.data && (
            <div className="grid gap-5 xl:grid-cols-2">
              <ArenaStatementCard data={statement.data} />
              <div className="min-w-0 space-y-2 xl:sticky xl:top-4 xl:self-start">
                <CodeIde key={statement.data.label} storageKey={`arena-${id}-${statement.data.label}`} samples={statement.data.samples.map((s) => ({ input: s.input, output: s.output }))}
                  languages={statement.data.languages.filter((l): l is Lang => l === 'cpp' || l === 'python' || l === 'java')}
                  submitLabel={`Submit ${statement.data.label}`} submitDisabled={!canSubmit} height={440}
                  onSubmit={async (language, source) => {
                    await api.post(`/api/contests/${id}/problems/${statement.data!.label}/submissions`, { language, source })
                    mine.reload(); setTab('mine')
                  }} />
                {!canSubmit && <p className="text-sm text-slate-400">{state === 'upcoming' ? 'Submissions open when the contest starts.' : 'Submissions are closed. You can still run code here.'}</p>}
              </div>
            </div>
          )}
          {statement.error && <p role="alert" className="text-sm text-rose-300">{statement.error}</p>}
        </div>
      )}

      {tab === 'mine' && (
        <ul className="space-y-2">
          {mine.data?.map((m) => {
            const v = verdictLook(m.verdict)
            return (
              <li key={m.id} className={`${card} flex flex-wrap items-start gap-x-4 gap-y-2`}>
                <span className="flex h-9 w-9 items-center justify-center rounded-lg bg-slate-800 text-base font-bold">{m.label}</span>
                <div className="min-w-0 flex-1 space-y-1">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ring-1 ${v.cls}`}>{v.label}</span>
                    <span className="text-xs text-slate-400">{m.language}{m.seconds !== null && m.verdict !== 'Pending' ? ` · ${m.seconds}s` : ''} · {new Date(m.at).toLocaleTimeString()}</span>
                  </div>
                  {m.detail && <pre className="whitespace-pre-wrap rounded-md bg-slate-950 p-2 text-xs text-slate-300">{m.detail}</pre>}
                </div>
              </li>
            )
          })}
          {mine.data?.length === 0 && <li className="text-slate-400">No runs yet. Solve a problem and press Submit.</li>}
        </ul>
      )}

      {tab === 'board' && <Scoreboard board={board} live={live} staff={staff} liveView={liveView} setLiveView={setLiveView} />}

      {tab === 'manage' && staff && (
        <div className="space-y-4">
          <div className={`${card} flex flex-wrap items-center gap-3`}>
            <button type="button" className={button} onClick={rejudge}>Rejudge judge errors</button>
            <button type="button" className={`${button} hover:!border-rose-500 hover:!text-rose-300`} onClick={remove}>Delete contest</button>
            <span role="status" className="text-sm text-slate-300">{note}</span>
          </div>
          <p className="text-sm text-slate-400">Problems in this contest: {data.problems.length ? data.problems.map((p) => `${p.label} (${p.title})`).join(', ') : 'none yet'}.</p>
          {state === 'upcoming'
            ? <AddProblem id={id} onDone={() => reload()} />
            : <p className="rounded-lg border border-slate-700 p-3 text-sm text-slate-300">Problems can only be added before the contest starts. Create a new contest with a later start time to add more.</p>}
        </div>
      )}
    </div>
  )
}
