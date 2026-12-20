import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { Navigate, useLocation } from 'react-router-dom'
import { api, ApiError, SESSION_EXPIRED_EVENT } from './api'
import { announceSessionChange, listenForSessionChange, onSessionUserChanged } from './lib/session'

export type Profile = { id: string; email: string; displayName: string; codeforcesHandle: string | null; roles: string[]; codeforcesVerified?: boolean }

type Auth = {
  user: Profile | null
  loading: boolean
  refresh: () => Promise<void>
  logout: () => Promise<void>
}

const AuthContext = createContext<Auth | null>(null)

// A tab that was hidden is checked again when it comes back, but not more often than this.
const RECHECK_MS = 30_000

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<Profile | null>(null)
  const [loading, setLoading] = useState(true)
  const currentId = useRef<string | null>(null)
  const resolvedOnce = useRef(false)

  // Shows the new state and, when the account is not the same as before, drops everything the previous account left in the browser.
  const apply = useCallback((profile: Profile | null) => {
    const nextId = profile?.id ?? null
    if (nextId !== currentId.current) {
      onSessionUserChanged(currentId.current, nextId, !resolvedOnce.current)
      currentId.current = nextId
      if (resolvedOnce.current) announceSessionChange() // other tabs re-check; opening a tab is not a change
    }
    resolvedOnce.current = true
    setUser(profile)
  }, [])

  const refresh = useCallback(async () => {
    try {
      apply(await api.get<Profile>('/api/profile'))
    } catch (e) {
      // A network hiccup or a server error is not a sign-out: keep what is shown. Anything else means there is no session.
      const transient = e instanceof ApiError && (e.status === 0 || e.status >= 500)
      if (!transient || currentId.current === null) apply(null)
    } finally {
      setLoading(false)
    }
  }, [apply])

  const logout = useCallback(async () => {
    await api.post('/api/auth/logout').catch(() => {})
    await refresh()
  }, [refresh])

  useEffect(() => void refresh(), [refresh])

  useEffect(() => {
    let last = Date.now()
    let checking = false
    const check = () => {
      if (checking) return
      checking = true
      last = Date.now()
      void refresh().finally(() => { checking = false })
    }
    const onExpired = () => { if (currentId.current !== null) check() }
    const onVisible = () => {
      if (document.visibilityState === 'visible' && currentId.current !== null && Date.now() - last > RECHECK_MS) check()
    }
    window.addEventListener(SESSION_EXPIRED_EVENT, onExpired)
    document.addEventListener('visibilitychange', onVisible)
    const stopListening = listenForSessionChange(() => void refresh())
    return () => {
      window.removeEventListener(SESSION_EXPIRED_EVENT, onExpired)
      document.removeEventListener('visibilitychange', onVisible)
      stopListening()
    }
  }, [refresh])

  return <AuthContext.Provider value={{ user, loading, refresh, logout }}>{children}</AuthContext.Provider>
}

export const useAuth = () => useContext(AuthContext)!

// Convenience only: the API enforces access on every request.
export function Protected({ roles, children }: { roles?: string[]; children: ReactNode }) {
  const { user, loading } = useAuth()
  const location = useLocation()

  if (loading) return <p className="text-slate-400">Loading…</p>
  if (!user) return <Navigate to="/login" replace state={{ from: location.pathname }} />
  if (roles && !roles.some((r) => user.roles.includes(r)))
    return <p className="text-slate-400">This page is for coaches. Ask an admin for access.</p>
  return children
}
