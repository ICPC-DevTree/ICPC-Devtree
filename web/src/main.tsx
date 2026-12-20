import { Component, lazy, StrictMode, Suspense, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom'
import { AuthProvider, Protected } from './auth'
import Layout from './components/Layout'
import { modules } from './modules'
import { ConfirmEmail, ForgotPassword, Login, ProfilePage, Register, ResendConfirmation, ResetPassword } from './pages/Account'
import ComingSoon from './pages/ComingSoon'
import { ErrorIndex, ErrorPage } from './pages/Errors'
const Editorials = lazy(() => import('./pages/Editorials'))
import Home from './pages/Home'
const ProblemDetail = lazy(() => import('./pages/ProblemDetail'))
import Problems from './pages/Problems'
const Progress = lazy(() => import('./pages/Progress'))
const ArenaList = lazy(() => import('./pages/Arena').then((m) => ({ default: m.ArenaList })))
const ContestPage = lazy(() => import('./pages/Arena').then((m) => ({ default: m.ContestPage })))
const Coach = lazy(() => import('./pages/Coach'))
const TeamManagement = lazy(() => import('./pages/TeamManagement'))
const Visualizer = lazy(() => import('./pages/Visualizer'))
import Teams, { Join } from './pages/Teams'
import TelegramPage from './pages/Telegram'
const Understand = lazy(() => import('./pages/Understand'))
import './index.css'

// A page chunk that cannot be loaded (old cached files after an update, server restarting) would otherwise
// leave a blank screen. Show what happened and a reload button instead.
class PageErrorBoundary extends Component<{ children: ReactNode }, { error: Error | null }> {
  state = { error: null as Error | null }
  static getDerivedStateFromError(error: Error) { return { error } }
  render() {
    if (!this.state.error) return this.props.children
    return (
      <div role="alert" className="mx-auto max-w-xl space-y-3 p-6 text-slate-300">
        <h1 className="text-xl font-semibold">This page could not be loaded</h1>
        <p className="text-sm text-slate-400">{this.state.error.message}</p>
        <p className="text-sm text-slate-400">Try a hard refresh (Ctrl+F5). If it keeps happening, run diagnose.ps1 on the server PC.</p>
        <button type="button" className="rounded-md border border-slate-700 px-3 py-1.5 text-sm hover:border-cyan-500" onClick={() => location.reload()}>Reload</button>
      </div>
    )
  }
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <AuthProvider>
        <PageErrorBoundary>
        <Suspense fallback={<p className="p-6 text-slate-400">Loading…</p>}>
        <Routes>
          <Route element={<Layout />}>
            <Route index element={<Home />} />
            <Route path="/problems" element={<Problems />} />
            <Route path="/problems/:id" element={<ProblemDetail />} />
          <Route path="/teams" element={<Protected><Teams /></Protected>} />
          <Route path="/join" element={<Protected><Join /></Protected>} />
          <Route path="/telegram" element={<Protected><TelegramPage /></Protected>} />
          <Route path="/coach" element={<Protected roles={['Coach', 'Admin']}><Coach /></Protected>} />
          <Route path="/team-management" element={<Protected roles={['Coach', 'Admin']}><TeamManagement /></Protected>} />
          <Route path="/visualizer" element={<Visualizer />} />
          <Route path="/arena" element={<Protected><ArenaList /></Protected>} />
          <Route path="/arena/:id" element={<Protected><ContestPage /></Protected>} />
          <Route path="/errors" element={<ErrorIndex />} />
          <Route path="/errors/:code" element={<ErrorPage />} />
          <Route path="/understand" element={<Protected><Understand /></Protected>} />
            <Route path="/progress" element={<Protected><Progress /></Protected>} />
            <Route path="/editorials" element={<Editorials />} />
            {modules.filter((m) => !['/problems', '/progress', '/errors', '/understand', '/teams', '/telegram', '/coach', '/team-management', '/visualizer', '/arena'].includes(m.path)).map((m) => (
              <Route
                key={m.path}
                path={m.path}
                element={
                  m.access === 'public'
                    ? <ComingSoon module={m} />
                    : <Protected roles={m.access === 'coach' ? ['Coach', 'Admin'] : undefined}><ComingSoon module={m} /></Protected>
                }
              />
            ))}
            <Route path="/login" element={<Login />} />
            <Route path="/register" element={<Register />} />
            <Route path="/confirm-email" element={<ConfirmEmail />} />
            <Route path="/resend-confirmation" element={<ResendConfirmation />} />
            <Route path="/forgot-password" element={<ForgotPassword />} />
            <Route path="/reset-password" element={<ResetPassword />} />
            <Route path="/profile" element={<Protected><ProfilePage /></Protected>} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Route>
        </Routes>
        </Suspense>
        </PageErrorBoundary>
      </AuthProvider>
    </BrowserRouter>
  </StrictMode>,
)
