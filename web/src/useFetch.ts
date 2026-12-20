import { useCallback, useEffect, useState } from 'react'
import { api } from './api'

// Answers seen in the last minute are shown at once while a fresh copy loads in the background,
// so going back to a page (or a filter) never starts from an empty "Loading...".
const cache = new Map<string, { data: unknown; at: number }>()
const FRESH_MS = 60_000
// Changes whenever the cache is cleared (sign-out, another account): an answer that was already on its way
// then belongs to the previous account and is not stored.
let generation = 0

export function clearFetchCache() { cache.clear(); generation++ }

// GET with loading/error state; stale responses are ignored when the URL changes.
// An empty or non-JSON answer is reported as an error, so a page never waits on "Loading..." forever.
// keepPrevious: while a new URL loads, keep showing the previous answer (lists with filters/paging).
export function useFetch<T>(url: string | null, options?: { keepPrevious?: boolean }) {
  const keepPrevious = options?.keepPrevious ?? false
  const [state, setState] = useState<{ url: string; data?: T; error?: string }>({ url: '' })
  const [version, setVersion] = useState(0)

  useEffect(() => {
    if (url === null) return
    let current = true
    const startedIn = generation
    const cached = version === 0 ? cache.get(url) : undefined
    if (cached && Date.now() - cached.at < FRESH_MS) setState({ url, data: cached.data as T })
    api.get<T>(url)
      .then((data) => {
        if (!current) return
        if (data === undefined || data === null) setState({ url, error: 'The server sent an empty answer. Check: docker compose logs api' })
        else { if (startedIn === generation) cache.set(url, { data, at: Date.now() }); setState({ url, data }) }
      })
      .catch((e: Error) => {
        if (!current) return
        // A failed refresh keeps what is already on screen for the same URL.
        setState((s) => (s.url === url && s.data !== undefined ? s : { url, error: e.message }))
      })
    return () => { current = false }
  }, [url, version])

  const reload = useCallback(() => { clearFetchCache(); setVersion((v) => v + 1) }, [])
  const stale = state.url !== url
  return {
    data: stale && !keepPrevious ? undefined : state.data,
    error: stale ? undefined : state.error,
    loading: stale,
    reload,
  }
}
