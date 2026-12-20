import { affectsProblemLibrary, invalidateProblemLibrary } from './lib/problemLibraryCache'

// Sent on window when a request that needs a session is answered with 401, so the app notices an expired or
// revoked session at once (see auth.tsx) instead of leaving a signed-in looking page behind.
export const SESSION_EXPIRED_EVENT = 'devtree:session-expired'

export class ApiError extends Error {
  status: number
  // True when the caller cancelled the request (for example the user moved on to another page): not a failure to report.
  cancelled: boolean
  constructor(status: number, message: string, cancelled = false) {
    super(message)
    this.status = status
    this.cancelled = cancelled
  }
}

type ErrorBody = { title?: string; errors?: Record<string, string[]> }

// The text shown to the user for a failed request. Never includes server internals.
export function errorMessage(status: number, body: ErrorBody | undefined): string {
  const details = body?.errors ? Object.values(body.errors).flat().join(' ') : ''
  const fallback = status === 429 ? 'Too many attempts. Wait a few minutes and try again.' : 'Something went wrong. Try again.'
  return details || (status === 429 ? fallback : body?.title) || fallback
}

// A page read (GET) that hangs is cancelled after 15 seconds and tried once more; writes wait 40 s and the AI call 200 s.
async function send<T>(method: string, url: string, body?: unknown, attempt = 0, signal?: AbortSignal): Promise<T> {
  const headers: Record<string, string> = {}
  if (method !== 'GET') {
    // The CSRF token is bound to the signed-in user, so fetch a fresh one each time.
    headers['X-CSRF-TOKEN'] = (await send<{ token: string }>('GET', '/api/auth/csrf')).token
  }
  if (body !== undefined) headers['Content-Type'] = 'application/json'

  // A request that never answers would leave the page on "Loading..." forever, so every call has a limit (see below).
  const controller = new AbortController()
  const cancel = () => controller.abort()
  if (signal?.aborted) throw new ApiError(0, 'Request cancelled.', true)
  signal?.addEventListener('abort', cancel, { once: true })
  const isRead = method === 'GET'
  // The AI call is a POST that can legitimately run for a minute or more (the server itself waits up to 180 s for the model),
  // so it gets 200 s. If the model is down, the server answers with its own 502/503 message long before that.
  const isAi = url.startsWith('/api/understand')
  const timer = setTimeout(() => controller.abort(), isRead ? 15_000 : isAi ? 200_000 : 40_000)
  let res: Response
  let text: string
  try {
    res = await fetch(url, { method, headers, body: body === undefined ? undefined : JSON.stringify(body), signal: controller.signal })
    text = await res.text()
  } catch (e) {
    if (signal?.aborted) throw new ApiError(0, 'Request cancelled.', true)
    if (isRead && attempt < 1) return send<T>(method, url, body, attempt + 1, signal)
    throw new ApiError(0, (e as Error).name === 'AbortError'
      ? 'The server took too long to answer. Try again, or check: docker compose logs api'
      : 'Cannot reach the server. Check that the site is running.')
  } finally {
    clearTimeout(timer)
    signal?.removeEventListener('abort', cancel)
  }
  let data: unknown
  try { data = text ? JSON.parse(text) : undefined } catch { data = undefined }

  if (res.status === 401 && typeof window !== 'undefined' && !url.startsWith('/api/auth/') && url.split('?')[0] !== '/api/profile')
    window.dispatchEvent(new Event(SESSION_EXPIRED_EVENT))
  if (!res.ok) throw new ApiError(res.status, errorMessage(res.status, data as ErrorBody | undefined))
  return data as T
}

// A write that may change what the Problem Library shows drops the browser's cached pages once it has finished
// (also when it failed or timed out: the server may have saved it anyway).
async function write<T>(method: string, url: string, body?: unknown): Promise<T> {
  try {
    return await send<T>(method, url, body)
  } finally {
    if (affectsProblemLibrary(url)) invalidateProblemLibrary()
  }
}

export const api = {
  get: <T>(url: string, options?: { signal?: AbortSignal }) => send<T>('GET', url, undefined, 0, options?.signal),
  post: <T = void>(url: string, body?: unknown) => write<T>('POST', url, body),
  put: <T = void>(url: string, body?: unknown) => write<T>('PUT', url, body),
  delete: <T = void>(url: string) => write<T>('DELETE', url),
}
