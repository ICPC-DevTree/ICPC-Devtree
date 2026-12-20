import { useCallback, useEffect, useState } from 'react'
import { api } from '../api'
import { getCached, problemLibraryGeneration, putCached, REVALIDATE_MS } from './problemLibraryCache'

// One page of the library, with the browser cache in front of the server:
// - a cached page shows immediately; if it is older than REVALIDATE_MS it is refreshed quietly behind the scenes;
// - changing the URL (page, filter, search) cancels the request that is no longer wanted, so slow answers
//   never pile up behind the one the user is waiting for;
// - while the next page loads the previous one stays on screen (keepPrevious behaviour of the other lists).
export function useProblemLibrary<T>(url: string) {
  const [state, setState] = useState<{ url: string; data?: T; error?: string }>({ url: '' })
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    const controller = new AbortController()
    // "Try again" and reload() skip the cache and ask the server.
    const hit = attempt === 0 ? getCached<T>(url) : undefined
    if (hit) {
      setState({ url, data: hit.data })
      if (hit.age < REVALIDATE_MS) return
    }
    const generation = problemLibraryGeneration()
    api.get<T>(url, { signal: controller.signal })
      .then((data) => {
        if (data === undefined || data === null) {
          setState({ url, error: 'The server sent an empty answer. Check: docker compose logs api' })
          return
        }
        putCached(url, data, generation)
        setState({ url, data })
      })
      .catch((e: Error & { cancelled?: boolean }) => {
        if (e.cancelled) return
        // A failed quiet refresh keeps the copy that is already on screen.
        setState((s) => (s.url === url && s.data !== undefined ? s : { url, error: e.message }))
      })
    return () => controller.abort()
  }, [url, attempt])

  const reload = useCallback(() => setAttempt((a) => a + 1), [])
  const stale = state.url !== url
  return {
    data: state.data,
    error: stale ? undefined : state.error,
    loading: stale,
    reload,
  }
}

const inflight = new Set<string>()

// Quietly fetches a page the user is likely to open next, so pressing "Next" feels instant.
export function prefetchProblemPage(url: string) {
  if (inflight.has(url) || getCached(url)) return
  inflight.add(url)
  const generation = problemLibraryGeneration()
  api.get(url)
    .then((data) => { if (data !== undefined && data !== null) putCached(url, data, generation) })
    .catch(() => { /* only an optimisation: the real request reports errors */ })
    .finally(() => inflight.delete(url))
}
