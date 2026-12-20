import { useState } from 'react'
import { api } from '../api'
import { useFetch } from '../useFetch'

type Student = {
  userId: string; name: string; handle: string | null; solved: number; lastActiveAt: string | null
  daysIdle: number | null; stuck: boolean; attended: number; sessionsTotal: number
}
type Roster = { stuckDays: number; students: Student[] }
type Solved = { problemId: number; title: string; rating: number | null; solvers: string[] }
type Session = { id: number; date: string; title: string; attendeeIds: string[] }

const card = 'card'
const button = 'btn btn-sm'
const input = 'field !py-1.5'
const tabs = ['Roster', 'Solved', 'Attendance'] as const

function status(s: Student, stuckDays: number) {
  if (!s.handle) return { text: 'No handle', cls: 'text-slate-400' }
  if (s.lastActiveAt === null) return { text: 'Stuck: no activity yet', cls: 'text-amber-300' }
  if (s.stuck) return { text: `Stuck: ${s.daysIdle} days idle`, cls: 'text-amber-300' }
  return { text: s.daysIdle === 0 ? 'Active today' : `Active, ${s.daysIdle}d ago (limit ${stuckDays})`, cls: 'text-emerald-300' }
}

function Exports({ kind }: { kind: 'roster' | 'solved' | 'attendance' }) {
  return <a className={button} href={`/api/coach/export/${kind}.csv`} download>Export CSV</a>
}

function RosterTab({ roster }: { roster: Roster }) {
  const [onlyStuck, setOnlyStuck] = useState(false)
  const rows = roster.students.filter((s) => !onlyStuck || s.stuck)
  const stuck = roster.students.filter((s) => s.stuck).length
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-3">
        <p className="text-sm text-slate-300">{roster.students.length} students, {stuck} stuck (no submission for {roster.stuckDays} days).</p>
        <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={onlyStuck} onChange={(e) => setOnlyStuck(e.target.checked)} />Only stuck</label>
        <Exports kind="roster" />
      </div>
      <div className="card overflow-x-auto !p-2">
        <table className="w-full text-left text-sm">
          <thead><tr><th className="th">Student</th><th className="th">Handle</th><th className="th">Solved</th><th className="th">Status</th><th className="th">Attended</th></tr></thead>
          <tbody>
            {rows.map((s) => {
              const st = status(s, roster.stuckDays)
              return (
                <tr key={s.userId} className="border-t border-slate-800">
                  <td className="px-4 py-2.5">{s.name}</td>
                  <td className="px-4 py-2.5">{s.handle ?? '-'}</td>
                  <td className="px-4 py-2.5">{s.solved}</td>
                  <td className={`px-4 py-2.5 ${st.cls}`}>{st.text}</td>
                  <td className="px-4 py-2.5">{s.attended}/{s.sessionsTotal}</td>
                </tr>
              )
            })}
            {rows.length === 0 && <tr><td colSpan={5} className="py-3 text-slate-400">Nobody here.</td></tr>}
          </tbody>
        </table>
      </div>
    </div>
  )
}

function SolvedTab() {
  const [days, setDays] = useState(30)
  const { data, error, loading } = useFetch<Solved[]>(`/api/coach/solved?days=${days}`)
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-3">
        <label className="text-sm">Last{' '}
          <select className={input} value={days} onChange={(e) => setDays(Number(e.target.value))}>
            {[7, 30, 90, 365].map((d) => <option key={d} value={d}>{d} days</option>)}
          </select>
        </label>
        <Exports kind="solved" />
        <span className="text-xs text-slate-500">The CSV always covers the last 30 days.</span>
      </div>
      {loading && <p role="status">Loading…</p>}
      {error && <p role="alert" className="text-red-400">{error}</p>}
      {data && (
        <ul className="space-y-2">
          {data.map((p) => (
            <li key={p.problemId} className={card}>
              <div className="font-medium">{p.title} <span className="text-sm text-slate-400">{p.rating ?? 'unrated'}</span></div>
              <div className="text-sm text-slate-300">{p.solvers.length} solved: {p.solvers.join(', ')}</div>
            </li>
          ))}
          {data.length === 0 && <li className="text-slate-400">Nobody solved anything in this period.</li>}
        </ul>
      )}
    </div>
  )
}

function SessionCard({ s, students, onChange }: { s: Session; students: Student[]; onChange: () => void }) {
  const [present, setPresent] = useState(new Set(s.attendeeIds))
  const [message, setMessage] = useState('')
  const toggle = (id: string) => setPresent((p) => { const n = new Set(p); if (!n.delete(id)) n.add(id); return n })

  async function save() {
    setMessage('')
    try {
      await api.put(`/api/coach/sessions/${s.id}/attendance`, { userIds: [...present] })
      setMessage('Saved.')
      onChange()
    } catch (e) { setMessage((e as Error).message) }
  }
  async function remove() {
    if (!window.confirm(`Delete "${s.title}" and its attendance?`)) return
    try { await api.delete(`/api/coach/sessions/${s.id}`); onChange() } catch (e) { setMessage((e as Error).message) }
  }

  return (
    <li className={`${card} space-y-2`}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-medium">{s.title} <span className="text-sm text-slate-400">{s.date}</span></h3>
        <span className="text-sm text-slate-400">{present.size} of {students.length} present</span>
      </div>
      <ul className="grid gap-1 sm:grid-cols-2">
        {students.map((st) => (
          <li key={st.userId}>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={present.has(st.userId)} onChange={() => toggle(st.userId)} />{st.name}
            </label>
          </li>
        ))}
      </ul>
      <div className="flex items-center gap-3">
        <button type="button" className={button} onClick={save}>Save attendance</button>
        <button type="button" className={button} onClick={remove}>Delete session</button>
        <span role="status" className="text-xs text-slate-400">{message}</span>
      </div>
    </li>
  )
}

function AttendanceTab({ students, onChange }: { students: Student[]; onChange: () => void }) {
  const { data, error, reload } = useFetch<Session[]>('/api/coach/sessions')
  const [title, setTitle] = useState('')
  const [date, setDate] = useState(new Date().toISOString().slice(0, 10))
  const [message, setMessage] = useState('')

  async function create(e: React.FormEvent) {
    e.preventDefault()
    setMessage('')
    try {
      await api.post('/api/coach/sessions', { title, date })
      setTitle('')
      reload(); onChange()
    } catch (err) { setMessage((err as Error).message) }
  }
  const changed = () => { reload(); onChange() }

  return (
    <div className="space-y-3">
      <form onSubmit={create} className="flex flex-wrap items-end gap-3">
        <label className="text-sm">Title<br /><input className={input} value={title} maxLength={100} required onChange={(e) => setTitle(e.target.value)} /></label>
        <label className="text-sm">Date<br /><input className={input} type="date" value={date} required onChange={(e) => setDate(e.target.value)} /></label>
        <button className={button} type="submit">Add session</button>
        <Exports kind="attendance" />
      </form>
      {message && <p role="alert" className="text-red-400">{message}</p>}
      {error && <p role="alert" className="text-red-400">{error}</p>}
      <ul className="space-y-3">
        {data?.map((s) => <SessionCard key={s.id} s={s} students={students} onChange={changed} />)}
        {data?.length === 0 && <li className="text-slate-400">No sessions yet. Add the first one above.</li>}
      </ul>
    </div>
  )
}

export default function Coach() {
  const [tab, setTab] = useState<(typeof tabs)[number]>('Roster')
  const { data, error, loading, reload } = useFetch<Roster>('/api/coach/roster')
  return (
    <div className="space-y-4">
      <h1 className="page-title">Coach Dashboard</h1>
      <p className="page-sub">Students appear with their display name and Codeforces handle only. Emails are not shown.</p>
      {data && (
        <dl className="grid grid-cols-2 gap-3 lg:grid-cols-3">
          <div className="stat"><dt className="eyebrow">Students</dt><dd className="stat-value">{data.students.length}</dd></div>
          <div className="stat"><dt className="eyebrow">Stuck</dt><dd className="stat-value text-amber-300">{data.students.filter((x) => x.stuck).length}</dd></div>
          <div className="stat"><dt className="eyebrow">Avg solved</dt><dd className="stat-value">{data.students.length ? Math.round(data.students.reduce((n, x) => n + x.solved, 0) / data.students.length) : 0}</dd></div>
        </dl>
      )}
      <div role="tablist" className="flex gap-2">
        {tabs.map((t) => (
          <button key={t} role="tab" aria-selected={tab === t} onClick={() => setTab(t)}
            className={`btn btn-sm ${tab === t ? 'btn-primary' : ''}`}>{t}</button>
        ))}
      </div>
      {loading && <p role="status">Loading…</p>}
      {error && <p role="alert" className="text-red-400">{error}</p>}
      {data && tab === 'Roster' && <RosterTab roster={data} />}
      {tab === 'Solved' && <SolvedTab />}
      {data && tab === 'Attendance' && <AttendanceTab students={[...data.students].sort((a, b) => a.name.localeCompare(b.name))} onChange={reload} />}
    </div>
  )
}
