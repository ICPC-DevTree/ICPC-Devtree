import { useState } from 'react'
import { api } from '../api'
import { useAuth } from '../auth'
import { useFetch } from '../useFetch'

type CoachRef = { kind: 'user' | 'virtual'; id: string; name: string }
type Summary = { id: number; name: string; institution: string | null; memberCount: number; coach: CoachRef | null }
type Member = { userId: string; displayName: string; handle: string | null; email: string | null; isCaptain: boolean }
type Detail = { id: number; name: string; institution: string | null; coach: CoachRef | null; minSize: number; maxSize: number; members: Member[] }
type CoachItem = { kind: 'user' | 'virtual'; id: string; name: string; email: string | null; institution: string | null; teamCount: number; studentCount: number }
type StudentLink = { userId: string; displayName: string; handle: string | null; email: string; coachId: string | null; coachName: string | null }
type Free = { userId: string; displayName: string; handle: string | null; email: string | null }

const button = 'btn btn-sm'
const coachValue = (c: CoachRef | null) => (c ? `${c.kind}:${c.id}` : '')

function useAct(reload: () => void) {
  const [error, setError] = useState('')
  async function act(run: () => Promise<unknown>, confirmText?: string) {
    if (confirmText && !confirm(confirmText)) return
    setError('')
    try { await run(); reload() } catch (e) { setError((e as Error).message) }
  }
  return { error, act }
}

function TeamDetail({ id, isAdmin, coaches, onChanged, onClose }: { id: number; isAdmin: boolean; coaches: CoachItem[]; onChanged: () => void; onClose: () => void }) {
  const team = useFetch<Detail>(`/api/manage/teams/${id}`)
  const [q, setQ] = useState('')
  const free = useFetch<Free[]>(`/api/manage/teams/free-students?q=${encodeURIComponent(q)}`)
  const [link, setLink] = useState('')
  const reloadAll = () => { team.reload(); free.reload(); onChanged() }
  const { error, act } = useAct(reloadAll)
  const t = team.data
  if (team.error) return <p className="text-sm text-rose-400">{team.error}</p>
  if (!t) return <p className="text-sm text-slate-400">Loading…</p>
  const full = t.members.length >= t.maxSize

  return (
    <section className="card space-y-4">
      <div className="flex items-start justify-between gap-3">
        <h2 className="card-title">{t.name}</h2>
        <button type="button" className={button} onClick={onClose}>Close</button>
      </div>
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}

      <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => {
        e.preventDefault()
        const f = new FormData(e.currentTarget)
        act(() => api.put(`/api/manage/teams/${t.id}`, { name: f.get('name'), institution: f.get('institution') }))
      }}>
        <label className="text-sm">Team name<br /><input name="name" className="field" defaultValue={t.name} required minLength={3} maxLength={40} /></label>
        <label className="text-sm">Institution<br /><input name="institution" className="field" defaultValue={t.institution ?? ''} maxLength={120} /></label>
        <button type="submit" className={button}>Save</button>
      </form>

      <div className="text-sm">
        <span className="text-slate-400">Coach: </span>
        {isAdmin ? (
          <select aria-label="Coach" className="field !py-1" value={coachValue(t.coach)} onChange={(e) => {
            const [kind, cid] = e.target.value.split(':')
            act(() => api.put(`/api/manage/teams/${t.id}/coach`, { coachUserId: kind === 'user' ? cid : null, virtualCoachId: kind === 'virtual' ? Number(cid) : null }))
          }}>
            <option value="">No coach</option>
            {coaches.map((c) => <option key={`${c.kind}:${c.id}`} value={`${c.kind}:${c.id}`}>{c.name}{c.kind === 'virtual' ? ' (virtual)' : ''}</option>)}
          </select>
        ) : <span className="text-slate-100">{t.coach?.name ?? 'You'}</span>}
      </div>

      <div>
        <h3 className="text-sm font-medium text-slate-200">Members ({t.members.length} of {t.maxSize}; a team needs at least {t.minSize})</h3>
        <ul className="mt-2 divide-y divide-slate-800 text-sm">
          {t.members.map((m) => (
            <li key={m.userId} className="flex items-center justify-between gap-3 py-2">
              <span className="text-slate-100">{m.displayName}{m.isCaptain && <span className="text-slate-500"> · captain</span>}{m.handle && <span className="text-slate-500"> · {m.handle}</span>}{m.email && <span className="text-slate-500"> · {m.email}</span>}</span>
              <button type="button" className={button} onClick={() => act(() => api.delete(`/api/manage/teams/${t.id}/members/${m.userId}`), `Remove ${m.displayName} from the team?`)}>Remove</button>
            </li>
          ))}
          {t.members.length === 0 && <li className="py-2 text-slate-400">No members yet.</li>}
        </ul>
      </div>

      {!full && (
        <div className="space-y-2">
          <h3 className="text-sm font-medium text-slate-200">Add a member</h3>
          <input aria-label="Search students" className="field w-full max-w-xs" placeholder={isAdmin ? 'Search by name, handle or email' : 'Search your students'} value={q} onChange={(e) => setQ(e.target.value)} />
          <ul className="max-h-48 divide-y divide-slate-800 overflow-y-auto text-sm">
            {free.data?.map((s) => (
              <li key={s.userId} className="flex items-center justify-between gap-3 py-1.5">
                <span>{s.displayName}{s.handle && <span className="text-slate-500"> · {s.handle}</span>}{s.email && <span className="text-slate-500"> · {s.email}</span>}</span>
                <button type="button" className={button} onClick={() => act(() => api.post(`/api/manage/teams/${t.id}/members`, { userId: s.userId }))}>Add</button>
              </li>
            ))}
            {free.data?.length === 0 && <li className="py-1.5 text-slate-400">{isAdmin ? 'No students without a team match.' : 'None of your students without a team match. Students are linked to you by an admin, or use an invite link.'}</li>}
          </ul>
          <button type="button" className={button} onClick={() => act(async () => setLink((await api.post<{ link: string }>(`/api/manage/teams/${t.id}/invite`)).link))}>Create invite link</button>
          {link && <input readOnly aria-label="Invite link" value={link} onFocus={(e) => e.target.select()} className="field w-full !py-1.5" />}
        </div>
      )}

      <button type="button" className={button} onClick={() => act(async () => { await api.delete(`/api/manage/teams/${t.id}`); onClose() }, `Delete team ${t.name}? This cannot be undone.`)}>Delete team</button>
    </section>
  )
}

function Teams({ isAdmin }: { isAdmin: boolean }) {
  const list = useFetch<Summary[]>('/api/manage/teams')
  const coaches = useFetch<CoachItem[]>(isAdmin ? '/api/manage/coaches' : null)
  const [open, setOpen] = useState<number | null>(null)
  const { error, act } = useAct(list.reload)
  const [coachChoice, setCoachChoice] = useState('')

  return (
    <div className="space-y-5">
      <section className="card space-y-3">
        <h2 className="card-title">Register a team</h2>
        <p className="text-xs text-slate-400">{isAdmin ? 'Pick the coach the team belongs to (or leave it empty and assign one later).' : 'The new team is assigned to you automatically.'}</p>
        <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => {
          e.preventDefault()
          const form = e.currentTarget
          const f = new FormData(form)
          const [kind, cid] = coachChoice.split(':')
          act(async () => {
            const r = await api.post<{ id: number }>('/api/manage/teams', {
              name: f.get('name'), institution: f.get('institution'),
              coachUserId: isAdmin && kind === 'user' ? cid : null, virtualCoachId: isAdmin && kind === 'virtual' ? Number(cid) : null,
            })
            form.reset(); setOpen(r.id)
          })
        }}>
          <label className="text-sm">Team name<br /><input name="name" className="field" required minLength={3} maxLength={40} /></label>
          <label className="text-sm">Institution<br /><input name="institution" className="field" maxLength={120} /></label>
          {isAdmin && (
            <label className="text-sm">Coach<br />
              <select className="field" value={coachChoice} onChange={(e) => setCoachChoice(e.target.value)}>
                <option value="">No coach yet</option>
                {coaches.data?.map((c) => <option key={`${c.kind}:${c.id}`} value={`${c.kind}:${c.id}`}>{c.name}{c.kind === 'virtual' ? ' (virtual)' : ''}</option>)}
              </select>
            </label>
          )}
          <button type="submit" className="btn btn-primary">Create team</button>
        </form>
        {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
      </section>

      <section className="card">
        <h2 className="card-title">{isAdmin ? 'All teams' : 'My teams'}</h2>
        {list.error && <p className="mt-2 text-sm text-rose-400">{list.error}</p>}
        <ul className="mt-3 divide-y divide-slate-800 text-sm">
          {list.data?.map((t) => (
            <li key={t.id} className="flex items-center justify-between gap-3 py-2">
              <div>
                <p className="text-slate-100">{t.name}{t.institution && <span className="text-slate-500"> · {t.institution}</span>}</p>
                <p className="text-xs text-slate-400">{t.memberCount} member{t.memberCount === 1 ? '' : 's'}{isAdmin && ` · Coach: ${t.coach ? t.coach.name + (t.coach.kind === 'virtual' ? ' (virtual)' : '') : 'none'}`}</p>
              </div>
              <button type="button" className={button} onClick={() => setOpen(open === t.id ? null : t.id)}>{open === t.id ? 'Hide' : 'Manage'}</button>
            </li>
          ))}
          {list.data?.length === 0 && <li className="py-2 text-slate-400">No teams yet. Register your first team above.</li>}
        </ul>
      </section>

      {open !== null && <TeamDetail key={open} id={open} isAdmin={isAdmin} coaches={coaches.data ?? []} onChanged={list.reload} onClose={() => { setOpen(null); list.reload() }} />}
    </div>
  )
}

function StudentAssignment({ coaches }: { coaches: CoachItem[] }) {
  const [q, setQ] = useState('')
  const students = useFetch<StudentLink[]>(`/api/manage/coaches/students?q=${encodeURIComponent(q)}`, { keepPrevious: true })
  const { error, act } = useAct(students.reload)
  return (
    <section className="card space-y-3">
      <h2 className="card-title">Students and their coach</h2>
      <p className="text-xs text-slate-400">A coach can put only their own students on teams and sees only them on the Coach dashboard. Choose who follows each student.</p>
      <input aria-label="Search students" className="field w-full max-w-xs" placeholder="Search by name, handle or email" value={q} onChange={(e) => setQ(e.target.value)} />
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
      <ul className="max-h-80 divide-y divide-slate-800 overflow-y-auto text-sm">
        {students.data?.map((s) => (
          <li key={s.userId} className="flex flex-wrap items-center justify-between gap-3 py-1.5">
            <span className="text-slate-100">{s.displayName}<span className="text-slate-500"> · {s.email}</span></span>
            <select aria-label={`Coach of ${s.displayName}`} className="field !py-1" value={s.coachId ?? ''}
              onChange={(e) => act(() => api.put(`/api/manage/coaches/students/${s.userId}/coach`, { coachUserId: e.target.value || null }))}>
              <option value="">No coach</option>
              {coaches.filter((c) => c.kind === 'user').map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </li>
        ))}
        {students.data?.length === 0 && <li className="py-1.5 text-slate-400">No students match.</li>}
      </ul>
    </section>
  )
}

function Coaches() {
  const list = useFetch<CoachItem[]>('/api/manage/coaches')
  const { error, act } = useAct(list.reload)
  const real = list.data?.filter((c) => c.kind === 'user') ?? []
  const virtuals = list.data?.filter((c) => c.kind === 'virtual') ?? []

  return (
    <div className="space-y-5">
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
      <section className="card space-y-3">
        <h2 className="card-title">Coaches (accounts)</h2>
        <p className="text-xs text-slate-400">How it works: the person registers on the site first, then you give them the Coach role here. Link students to a coach in the section below; a coach can then put those students on teams.</p>
        <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => {
          e.preventDefault(); const form = e.currentTarget
          act(async () => { await api.post('/api/manage/coaches', { email: new FormData(form).get('email') }); form.reset() })
        }}>
          <label className="text-sm">Email of a registered account<br /><input name="email" type="email" className="field" required /></label>
          <button type="submit" className="btn btn-primary">Make coach</button>
        </form>
        <ul className="divide-y divide-slate-800 text-sm">
          {real.map((c) => (
            <li key={c.id} className="flex flex-wrap items-center justify-between gap-3 py-2">
              <span className="text-slate-100">{c.name}<span className="text-slate-500"> · {c.email} · {c.teamCount} teams · {c.studentCount} students</span></span>
              <span className="flex gap-2">
                <button type="button" className={button} onClick={() => { const n = prompt('Display name', c.name); if (n && n.trim().length >= 2) act(() => api.put(`/api/manage/coaches/${c.id}`, { displayName: n })) }}>Rename</button>
                <button type="button" className={button} onClick={() => act(() => api.delete(`/api/manage/coaches/${c.id}`), `Remove the Coach role from ${c.name}? Their teams and students stay but lose this coach.`)}>Remove role</button>
              </span>
            </li>
          ))}
          {real.length === 0 && <li className="py-2 text-slate-400">No coaches yet.</li>}
        </ul>
      </section>

      <section className="card space-y-3">
        <h2 className="card-title">Virtual coaches</h2>
        <p className="text-xs text-slate-400">A virtual coach is a name on file with no account. Use one when the team's coach does not use this site; you can then assign them to teams like any coach.</p>
        <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => {
          e.preventDefault(); const form = e.currentTarget; const f = new FormData(form)
          act(async () => { await api.post('/api/manage/coaches/virtual', { name: f.get('name'), email: f.get('email'), institution: f.get('institution') }); form.reset() })
        }}>
          <label className="text-sm">Name<br /><input name="name" className="field" required minLength={2} maxLength={100} /></label>
          <label className="text-sm">Email (optional)<br /><input name="email" type="email" className="field" maxLength={256} /></label>
          <label className="text-sm">Institution (optional)<br /><input name="institution" className="field" maxLength={120} /></label>
          <button type="submit" className="btn btn-primary">Add virtual coach</button>
        </form>
        <ul className="divide-y divide-slate-800 text-sm">
          {virtuals.map((c) => (
            <li key={c.id} className="flex flex-wrap items-center justify-between gap-3 py-2">
              <span className="text-slate-100">{c.name}<span className="text-slate-500">{c.email && ` · ${c.email}`}{c.institution && ` · ${c.institution}`} · {c.teamCount} teams</span></span>
              <span className="flex gap-2">
                <button type="button" className={button} onClick={() => { const n = prompt('Name', c.name); if (n && n.trim().length >= 2) act(() => api.put(`/api/manage/coaches/virtual/${c.id}`, { name: n, email: c.email, institution: c.institution })) }}>Rename</button>
                <button type="button" className={button} onClick={() => act(() => api.delete(`/api/manage/coaches/virtual/${c.id}`), `Delete ${c.name}? Their teams stay without a coach.`)}>Delete</button>
              </span>
            </li>
          ))}
          {virtuals.length === 0 && <li className="py-2 text-slate-400">No virtual coaches.</li>}
        </ul>
      </section>
      <StudentAssignment coaches={list.data ?? []} />
    </div>
  )
}

export default function TeamManagement() {
  const { user } = useAuth()
  const isAdmin = !!user?.roles.includes('Admin')
  const [tab, setTab] = useState<'teams' | 'coaches'>('teams')
  return (
    <div className="space-y-5">
      <div>
        <h1 className="page-title">Team Management</h1>
        <p className="page-sub">{isAdmin ? 'Register and manage every team, and manage coaches.' : 'Register your teams, add your students and share invite links.'}</p>
      </div>
      {isAdmin && (
        <div className="flex gap-2" role="tablist">
          <button type="button" role="tab" aria-selected={tab === 'teams'} className={`btn btn-sm ${tab === 'teams' ? 'btn-primary' : ''}`} onClick={() => setTab('teams')}>Teams</button>
          <button type="button" role="tab" aria-selected={tab === 'coaches'} className={`btn btn-sm ${tab === 'coaches' ? 'btn-primary' : ''}`} onClick={() => setTab('coaches')}>Coaches</button>
        </div>
      )}
      {tab === 'teams' || !isAdmin ? <Teams isAdmin={isAdmin} /> : <Coaches />}
    </div>
  )
}
