import { useEffect, useState } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router-dom'
import { useAuth } from '../auth'
import { modules } from '../modules'

const linkClass = ({ isActive }: { isActive: boolean }) =>
  `block rounded-xl px-3 py-2 text-sm transition-colors focus-visible:outline-2 focus-visible:outline-cyan-400 ${
    isActive ? 'bg-cyan-400/10 font-medium text-cyan-300' : 'text-slate-300 hover:bg-slate-800/70 hover:text-slate-50'
  }`

// Short sidebar labels and order from the design reference. The module names stay as they are everywhere else.
const navLabel: Record<string, string> = {
  '/problems': 'Problems', '/progress': 'My Compass', '/errors': 'Error Archive', '/understand': 'Understand',
  '/teams': 'Teams', '/telegram': 'Telegram', '/coach': 'Coach', '/team-management': 'Team Mgmt', '/visualizer': 'Visualizer', '/arena': 'Arena',
}
const navOrder = ['/problems', '/understand', '/editorials', '/errors', '/progress', '/visualizer', '/telegram', '/teams', '/arena', '/coach', '/team-management']

// Sign-in pages use a split screen without the sidebar.
const authPaths = ['/login', '/register', '/confirm-email', '/resend-confirmation', '/forgot-password', '/reset-password']

function AuthShell() {
  return (
    <div className="grid min-h-screen md:grid-cols-2">
      <section className="flex flex-col justify-center gap-4 border-b border-slate-800 bg-slate-900 px-8 py-10 md:border-r md:border-b-0 md:px-16">
        <div className="font-display text-2xl font-bold text-slate-100">ICPC-DevTree</div>
        <ul className="space-y-3 text-sm text-slate-300">
          <li>Passwords hashed with ASP.NET Identity</li>
          <li>Lockout after 5 failed attempts</li>
          <li>Email-verified accounts</li>
        </ul>
      </section>
      <main className="flex items-center justify-center bg-slate-950 p-6 md:p-10">
        <div className="w-full max-w-md"><Outlet /></div>
      </main>
    </div>
  )
}

export default function Layout() {
  const [open, setOpen] = useState(false)
  const { pathname } = useLocation()
  const { user, logout } = useAuth()
  // Pages that need an account (or the coach role) are not listed until you are signed in with the right role.
  const visible = modules.filter((m) =>
    m.access === 'public' || (m.access === 'user' && !!user) || (m.access === 'coach' && !!user && (user.roles.includes('Coach') || user.roles.includes('Admin'))))
  useEffect(() => setOpen(false), [pathname])

  if (authPaths.includes(pathname)) return <AuthShell />

  const items = [
    ...visible.map((m) => ({ path: m.path, label: navLabel[m.path] ?? m.name })),
    { path: '/editorials', label: 'Editorials' },
  ].sort((a, b) => navOrder.indexOf(a.path) - navOrder.indexOf(b.path))
  // The Contest Arena keeps its original look; everything else uses the new design system.
  const legacy = /^\/arena(\/|$)/.test(pathname)

  return (
    <div className="min-h-screen md:grid md:grid-cols-[13.5rem_1fr]">
      <header className="flex items-center justify-between border-b border-slate-800 px-4 py-3 md:hidden">
        <span className="font-display font-bold">ICPC-DevTree</span>
        <button type="button" className="btn btn-sm" aria-expanded={open} aria-controls="sidebar" onClick={() => setOpen(!open)}>
          {open ? 'Close' : 'Menu'}
        </button>
      </header>
      <aside
        id="sidebar"
        className={`${open ? 'block' : 'hidden'} border-b border-slate-800 bg-slate-950 p-3 md:sticky md:top-0 md:block md:h-screen md:overflow-y-auto md:border-r md:border-b-0`}
      >
        <div className="hidden px-3 pt-2 pb-5 font-display text-lg font-bold tracking-tight text-slate-50 md:block">ICPC-DevTree</div>
        <nav aria-label="Modules" className="space-y-1">
          <NavLink to="/" end className={linkClass}>Home</NavLink>
          {items.map((m) => (
            <NavLink key={m.path} to={m.path} className={linkClass}>{m.label}</NavLink>
          ))}
        </nav>
        <nav aria-label="Account" className="mt-1 space-y-1">
          {user ? (
            <>
              <NavLink to="/profile" className={linkClass}>Profile</NavLink>
              <button type="button" onClick={logout} className={`w-full text-left ${linkClass({ isActive: false })}`}>
                Sign out
              </button>
              <p className="truncate px-3 pt-3 text-xs text-slate-500" title={user.displayName}>{user.displayName}</p>
            </>
          ) : (
            <NavLink to="/login" className={linkClass}>Sign in</NavLink>
          )}
        </nav>
      </aside>
      <main className={`min-w-0 p-5 ${legacy ? 'legacy-ui md:p-10' : 'md:px-9 md:py-10'}`}>
        <div className={`mx-auto ${/^\/(arena|problems)\/\d+/.test(pathname) ? 'max-w-7xl' : legacy ? 'max-w-5xl' : 'max-w-6xl'}`}>
          <Outlet />
        </div>
      </main>
    </div>
  )
}
