import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api'
import { useAuth } from '../auth'
import { useFetch } from '../useFetch'

const base = 'btn'

// Lets a student record a problem as solved by hand (no Codeforces handle needed).
export default function SolveButton({ problemId }: { problemId: number }) {
  const { user } = useAuth()
  if (!user) {
    return <p className="text-sm text-slate-400"><Link to="/login" className="link">Sign in</Link> to mark this problem as solved.</p>
  }
  return <Toggle problemId={problemId} />
}

function Toggle({ problemId }: { problemId: number }) {
  const solved = useFetch<number[]>('/api/progress/solved')
  const [override, setOverride] = useState<boolean | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const isSolved = override ?? solved.data?.includes(problemId) ?? false

  async function toggle() {
    setBusy(true)
    setError('')
    try {
      if (isSolved) await api.delete(`/api/progress/solved/${problemId}`)
      else await api.put(`/api/progress/solved/${problemId}`)
      setOverride(!isSolved)
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-3">
      <button type="button" onClick={toggle} disabled={busy || solved.loading}
        aria-pressed={isSolved}
        className={`${base} ${isSolved ? '!border-emerald-500/70 !text-emerald-300' : ''}`}>
        {isSolved ? '✓ Solved (click to undo)' : 'Mark as solved'}
      </button>
      {error && <p role="alert" className="text-sm text-rose-400">{error}</p>}
    </div>
  )
}
