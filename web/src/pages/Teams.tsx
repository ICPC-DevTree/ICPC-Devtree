import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { api } from '../api'
import BarChart from '../components/BarChart'
import { Field, Form } from '../components/Form'
import { useFetch } from '../useFetch'

type Member = { userId: string; displayName: string; handle: string | null; topTopics: string[] }
type Coverage = { topic: string; total: number; best: number; bestMember: string | null; covered: boolean }
type Team = { id: number; name: string; isCaptain: boolean; minSize: number; maxSize: number; members: Member[]; coverage: Coverage[] }
type Suggestion = { displayName: string; handle: string | null; adds: string[]; topTopics: string[] }

const card = 'card'
const button = 'btn btn-sm'

function Invite() {
  const [link, setLink] = useState('')
  const [message, setMessage] = useState('')

  async function create() {
    setMessage('')
    try {
      setLink((await api.post<{ link: string }>('/api/teams/invite')).link)
    } catch (e) {
      setMessage((e as Error).message)
    }
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(link)
      setMessage('Copied.')
    } catch {
      setMessage('Select the link and copy it.')
    }
  }

  return (
    <div className="space-y-2">
      <button type="button" className={button} onClick={create}>Create invite link</button>
      {link && (
        <div className="flex gap-2">
          <input readOnly aria-label="Invite link" value={link} onFocus={(e) => e.target.select()}
            className="field min-w-0 flex-1 !py-1.5" />
          <button type="button" className={button} onClick={copy}>Copy</button>
        </div>
      )}
      <p role="status" className="text-xs text-slate-400">{message || (link && 'The link works once, for 7 days, and only while there is room. Create one link per person.')}</p>
    </div>
  )
}

function Suggestions() {
  const { data, error } = useFetch<Suggestion[]>('/api/teams/suggestions')
  return (
    <section className={card}>
      <h2 className="card-title">Suggested teammates</h2>
      <p className="mt-1 text-xs text-slate-400">Students without a team who are strong where yours is weak. Based on solved problems by topic.</p>
      {error && <p className="mt-3 text-sm text-rose-400">{error}</p>}
      <ul className="mt-3 space-y-3 text-sm">
        {data?.map((s) => (
          <li key={`${s.displayName}${s.handle}`}>
            <p className="font-medium text-slate-100">{s.displayName}{s.handle && <span className="font-normal text-slate-500"> · {s.handle}</span>}</p>
            <p className="text-slate-300">Adds: {s.adds.join(', ')}</p>
            <p className="text-xs text-slate-500">Strongest in: {s.topTopics.join(', ')}</p>
          </li>
        ))}
        {data?.length === 0 && <li className="text-slate-400">No suggestions right now. They appear when students of your group verify a Codeforces handle and sync.</li>}
      </ul>
      <p className="mt-3 text-xs text-slate-500">To recruit someone, send them an invite link.</p>
    </section>
  )
}

function TeamView({ team, coachName, reload }: { team: Team; coachName: string | null; reload: () => void }) {
  const [error, setError] = useState('')
  const size = team.members.length
  const gaps = team.coverage.filter((c) => !c.covered).map((c) => c.topic)

  const chart = useMemo(() => ({
    labels: team.coverage.map((c) => c.topic),
    values: team.coverage.map((c) => c.total),
    notes: team.coverage.map((c) => (c.bestMember ? `Strongest: ${c.bestMember} (${c.best})` : 'Nobody has solved any')),
  }), [team.coverage])

  async function act(run: () => Promise<unknown>, confirmText?: string) {
    if (confirmText && !confirm(confirmText)) return
    setError('')
    try {
      await run()
      reload()
    } catch (e) {
      setError((e as Error).message)
    }
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="page-title">{team.name}</h1>
        <p className="page-sub">
          {size} of {team.maxSize} members{size < team.minSize ? `. A team needs at least ${team.minSize}.` : '.'}
          {coachName && <> Coach: {coachName}.</>}
        </p>
      </div>
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}

      <section className={card}>
        <h2 className="card-title">Members</h2>
        <ul className="mt-3 divide-y divide-slate-800 text-sm">
          {team.members.map((m, i) => (
            <li key={m.userId} className="flex items-center justify-between gap-3 py-2">
              <div className="min-w-0">
                <p className="text-slate-100">{m.displayName}{i === 0 && <span className="text-slate-500"> · captain</span>}{m.handle && <span className="text-slate-500"> · {m.handle}</span>}</p>
                <p className="text-xs text-slate-400">{m.topTopics.length ? `Strongest in: ${m.topTopics.join(', ')}` : 'No synced solves yet'}</p>
              </div>
              {team.isCaptain && i > 0 && (
                <button type="button" className={button}
                  onClick={() => act(() => api.delete(`/api/teams/members/${m.userId}`), `Remove ${m.displayName} from the team?`)}>Remove</button>
              )}
            </li>
          ))}
        </ul>
        {size < team.maxSize && <div className="mt-4"><Invite /></div>}
      </section>

      <BarChart title="Team coverage: problems solved per topic" unit="Solved" horizontal height={320} {...chart} />
      <p className="text-sm text-slate-400">
        {gaps.length === 0
          ? 'Every core topic has a member with at least 5 solved.'
          : `Needs a stronger member in: ${gaps.join(', ')}. (A topic counts as covered when one member has solved 5 or more.)`}
      </p>

      {size < team.maxSize && <Suggestions />}

      <button type="button" className={button}
        onClick={() => act(() => api.post('/api/teams/leave'), size === 1 ? 'Leave and delete this team?' : 'Leave this team?')}>Leave team</button>
    </div>
  )
}

export default function Teams() {
  const { data, error, loading, reload } = useFetch<{ team: Team | null; coachName: string | null }>('/api/teams/mine')
  if (error) return <p className="text-rose-400">{error}</p>
  if (loading || !data) return <p className="text-slate-400">Loading…</p>
  if (data.team) return <TeamView team={data.team} coachName={data.coachName} reload={reload} />

  return (
    <div className="mx-auto max-w-sm space-y-5">
      <h1 className="page-title">Team Builder</h1>
      <p className="text-sm text-slate-400">ICPC teams have 2 to 4 members. Create a team and invite people, or open an invite link someone sent you.</p>
      <Form submit="Create team" onSubmit={async (v) => { await api.post('/api/teams', v); reload() }}>
        <Field label="Team name" name="name" required minLength={3} maxLength={40} />
      </Form>
    </div>
  )
}

export function Join() {
  const token = useSearchParams()[0].get('token') ?? ''
  const navigate = useNavigate()
  const preview = useFetchPost(token)
  const [error, setError] = useState('')

  async function join() {
    setError('')
    try {
      await api.post('/api/teams/join', { token })
      navigate('/teams')
    } catch (e) {
      setError((e as Error).message)
    }
  }

  return (
    <div className="mx-auto max-w-sm space-y-4">
      <h1 className="page-title">Join a team</h1>
      {preview.error && <p className="text-rose-400">{preview.error}</p>}
      {!preview.data && !preview.error && <p className="text-slate-400">Loading…</p>}
      {preview.data && (
        <>
          <p className="text-slate-300">You were invited to <strong>{preview.data.teamName}</strong> ({preview.data.memberCount} of {preview.data.maxSize} members).</p>
          <button type="button" onClick={join} className="btn btn-primary">Join team</button>
        </>
      )}
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
      <p className="text-sm"><Link to="/teams" className="link">Back to Team Builder</Link></p>
    </div>
  )
}

// The preview is a POST (the token stays out of URLs and logs), so it cannot use useFetch.
function useFetchPost(token: string) {
  type Preview = { teamName: string; memberCount: number; maxSize: number }
  const [state, setState] = useState<{ token: string; data?: Preview; error?: string }>({ token: '' })

  useEffect(() => {
    if (!token) return
    let current = true
    api.post<Preview>('/api/teams/preview', { token })
      .then((data) => current && setState({ token, data }))
      .catch((e: Error) => current && setState({ token, error: e.message }))
    return () => { current = false }
  }, [token])

  if (!token) return { error: 'This invite link is incomplete.' } as { data?: Preview; error?: string }
  return state.token === token ? state : {}
}
