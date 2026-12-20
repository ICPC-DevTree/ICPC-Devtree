import { useEffect, useState } from 'react'
import { Link, Navigate, useLocation } from 'react-router-dom'
import { api } from '../api'
import { useAuth } from '../auth'
import { Card, Field, Form } from '../components/Form'
import { readLinkParams } from '../lib/linkParams'

const linkClass = 'text-cyan-400 hover:underline'
const email = <Field label="Email" name="email" type="email" autoComplete="email" required maxLength={256} />
const newPassword = (
  <Field label="Password (10+ characters, with upper, lower, digit and symbol)" name="password" type="password"
    autoComplete="new-password" required minLength={10} maxLength={128} />
)

// Reads the secret from the emailed link, then removes it from the address bar and the browser history.
function useLinkParams() {
  const [params] = useState(() => readLinkParams(window.location.hash, window.location.search))
  useEffect(() => {
    if (window.location.hash || window.location.search) window.history.replaceState(null, '', window.location.pathname)
  }, [])
  return params
}

export function Login() {
  const { user, refresh } = useAuth()
  const from = (useLocation().state as { from?: string } | null)?.from ?? '/'
  const [otpEnabled, setOtpEnabled] = useState(false)
  const [useOtp, setUseOtp] = useState(false)
  const [stateId, setStateId] = useState('')

  useEffect(() => {
    api.get<{ mojoAuth: boolean }>('/api/auth/providers').then((p) => setOtpEnabled(p.mojoAuth)).catch(() => {})
  }, [])

  if (user) return <Navigate to={from} replace />

  return (
    <Card title="Sign in">
      {!useOtp ? (
        <Form key="password" submit="Sign in" onSubmit={async (v) => { await api.post('/api/auth/login', v); await refresh() }}>
          {email}
          <Field label="Password" name="password" type="password" autoComplete="current-password" required maxLength={128} />
        </Form>
      ) : !stateId ? (
        <Form key="start" submit="Email me a code"
          onSubmit={async (v) => setStateId((await api.post<{ stateId: string }>('/api/auth/otp/start', v)).stateId)}>
          {email}
        </Form>
      ) : (
        <Form key="verify" submit="Verify code"
          onSubmit={async (v) => { await api.post('/api/auth/otp/verify', { stateId, code: v.code }); await refresh() }}>
          <Field label="Code from your email" name="code" inputMode="numeric" autoComplete="one-time-code" required maxLength={12} />
        </Form>
      )}
      {otpEnabled && (
        <button type="button" className={`text-sm ${linkClass}`} onClick={() => { setUseOtp(!useOtp); setStateId('') }}>
          {useOtp ? 'Use a password instead' : 'Sign in with an email code'}
        </button>
      )}
      <p className="flex justify-between text-sm">
        <Link className={linkClass} to="/register">Create account</Link>
        <Link className={linkClass} to="/forgot-password">Forgot password?</Link>
      </p>
    </Card>
  )
}

export function Register() {
  return (
    <Card title="Create account">
      <Form submit="Create account"
        onSubmit={async (v) => (await api.post<{ message: string }>('/api/auth/register', v)).message}>
        <Field label="Name" name="displayName" autoComplete="name" required minLength={2} maxLength={100} />
        {email}
        {newPassword}
      </Form>
      <p className="text-sm"><Link className={linkClass} to="/login">Already have an account? Sign in</Link></p>
    </Card>
  )
}

export function ConfirmEmail() {
  const params = useLinkParams()
  return (
    <Card title="Confirm your email">
      <Form submit="Confirm" onSubmit={async (v) => {
        await api.post('/api/auth/confirm-email', { userId: params.get('userId'), token: params.get('token'), password: v.password })
        return 'Email confirmed. You can sign in now.'
      }}>
        <p className="text-sm text-slate-400">Enter the password you chose when you registered to activate your account.</p>
        <Field label="Password" name="password" type="password" autoComplete="current-password" maxLength={128} />
      </Form>
      <p className="flex justify-between text-sm">
        <Link className={linkClass} to="/login">Sign in</Link>
        <Link className={linkClass} to="/resend-confirmation">Send a new link</Link>
      </p>
    </Card>
  )
}

function EmailOnly({ title, submit, url }: { title: string; submit: string; url: string }) {
  return (
    <Card title={title}>
      <Form submit={submit} onSubmit={async (v) => (await api.post<{ message: string }>(url, v)).message}>{email}</Form>
      <p className="text-sm"><Link className={linkClass} to="/login">Back to sign in</Link></p>
    </Card>
  )
}

export const ForgotPassword = () => <EmailOnly title="Reset password" submit="Send reset link" url="/api/auth/forgot-password" />
export const ResendConfirmation = () => <EmailOnly title="Confirm your email" submit="Send new link" url="/api/auth/resend-confirmation" />

export function ResetPassword() {
  const params = useLinkParams()
  return (
    <Card title="Choose a new password">
      <Form submit="Save password" onSubmit={async (v) => {
        await api.post('/api/auth/reset-password', { email: params.get('email'), token: params.get('token'), password: v.password })
        return 'Password changed. You can sign in now.'
      }}>
        {newPassword}
      </Form>
      <p className="text-sm"><Link className={linkClass} to="/login">Sign in</Link></p>
    </Card>
  )
}

// Proves that the handle in the form is really yours: you save a one-time code in your own Codeforces profile.
function HandleVerification({ handle, verified, onDone }: { handle: string | null; verified: boolean; onDone: () => Promise<void> }) {
  const [challenge, setChallenge] = useState<{ handle: string; code: string } | null>(null)
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)

  async function run(action: () => Promise<void>) {
    setBusy(true)
    setMessage('')
    try { await action() } catch (e) { setMessage((e as Error).message) } finally { setBusy(false) }
  }

  if (!handle) return null
  if (verified && !challenge) return <p className="text-sm text-emerald-400">Handle verified. Teammates and suggestions can show it.</p>
  return (
    <div className="space-y-2 text-sm">
      {!challenge && (
        <>
          <p className="text-slate-400">Your handle is not verified yet. Until it is, other people do not see it and you are not offered to other students as a teammate.</p>
          <button type="button" className="btn" disabled={busy}
            onClick={() => run(async () => setChallenge(await api.post<{ handle: string; code: string }>('/api/profile/codeforces/challenge', { handle })))}>
            Verify ownership of {handle}
          </button>
        </>
      )}
      {challenge && (
        <>
          <p className="text-slate-300">Open your Codeforces profile settings and put this code in your first name, last name, organization or city, then press Check. You can remove it afterwards. The code works for 30 minutes.</p>
          <input readOnly aria-label="Verification code" value={challenge.code} onFocus={(e) => e.target.select()} className="field w-full" />
          <button type="button" className="btn btn-primary" disabled={busy}
            onClick={() => run(async () => { await api.post('/api/profile/codeforces/verify'); setChallenge(null); await onDone() })}>
            Check
          </button>
        </>
      )}
      {message && <p role="alert" className="text-red-400">{message}</p>}
    </div>
  )
}

export function ProfilePage() {
  const { user, refresh } = useAuth()
  if (!user) return null
  return (
    <Card title="Your profile">
      <p className="text-sm text-slate-400">{user.email} · {user.roles.join(', ')}</p>
      <Form submit="Save" onSubmit={async (v) => {
        await api.put('/api/profile', { displayName: v.displayName, codeforcesHandle: v.codeforcesHandle || null })
        await refresh()
        return 'Saved.'
      }}>
        <Field label="Name" name="displayName" defaultValue={user.displayName} required minLength={2} maxLength={100} />
        <Field label="Codeforces handle" name="codeforcesHandle" defaultValue={user.codeforcesHandle ?? ''} maxLength={24} />
      </Form>
      <HandleVerification handle={user.codeforcesHandle} verified={!!user.codeforcesVerified} onDone={refresh} />
      <h2 className="text-lg font-semibold text-slate-100">Change password</h2>
      <Form key="change-password" submit="Change password" onSubmit={async (v) => {
        await api.post('/api/profile/change-password', { currentPassword: v.currentPassword, newPassword: v.password })
        return 'Password changed. Your other devices were signed out.'
      }}>
        <Field label="Current password" name="currentPassword" type="password" autoComplete="current-password" required maxLength={128} />
        {newPassword}
      </Form>
      <Form key="sign-out-others" submit="Sign out my other devices" onSubmit={async () => {
        await api.post('/api/profile/sign-out-other-sessions')
        return 'Every other session was signed out.'
      }}>
        <p className="text-sm text-slate-400">Use this if you signed in on a shared or lost device.</p>
      </Form>
    </Card>
  )
}
