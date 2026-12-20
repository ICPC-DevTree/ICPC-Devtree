// Browser-side cache for pages of the Problem Library.
//
// - A page that was loaded before is shown at once (next/previous, back button, coming back from a problem).
// - It expires: after REVALIDATE_MS it is still shown but refreshed quietly in the background; after TTL_MS it is dropped.
// - It is invalidated (everything is dropped) whenever this browser adds, changes or deletes a problem or editorial
//   (see api.ts), and other tabs of the same browser are told through a BroadcastChannel.
// - Copies are kept in sessionStorage too, so a reload of the tab does not start from an empty list.
//   The server has its own cache and answers a re-check with an empty 304, so a stale copy is corrected within one request.

export const TTL_MS = 5 * 60_000
export const REVALIDATE_MS = 30_000
const MAX_ENTRIES = 40
const STORAGE_KEY = 'devtree.problemLibrary.v1'
const CHANNEL = 'devtree-problem-library'

type Entry = { data: unknown; at: number }

// Map order = least recently used first.
const entries = new Map<string, Entry>()
let ready = false
let generation = 0
let persistTimer: number | undefined
let channel: BroadcastChannel | undefined

function start() {
  if (ready) return
  ready = true
  try {
    const raw = sessionStorage.getItem(STORAGE_KEY)
    const saved = raw ? (JSON.parse(raw) as [string, Entry][]) : []
    const now = Date.now()
    for (const [key, entry] of saved) {
      if (typeof key === 'string' && entry && typeof entry.at === 'number' && now - entry.at < TTL_MS) entries.set(key, entry)
    }
  } catch { /* storage unavailable or damaged: start empty */ }
  try {
    if (typeof BroadcastChannel !== 'undefined') {
      channel = new BroadcastChannel(CHANNEL)
      ;(channel as unknown as { unref?: () => void }).unref?.() // Node (tests) only: do not keep the process alive
      channel.onmessage = () => drop()
    }
  } catch { /* no cross-tab messages */ }
}

function persist() {
  persistTimer = undefined
  try {
    sessionStorage.setItem(STORAGE_KEY, JSON.stringify([...entries].slice(-MAX_ENTRIES)))
  } catch { /* quota or private mode: the in-memory copy still works */ }
}

function drop() {
  entries.clear()
  generation++
  if (persistTimer !== undefined) { window.clearTimeout(persistTimer); persistTimer = undefined }
  try { sessionStorage.removeItem(STORAGE_KEY) } catch { /* ignore */ }
}

// Changes on every invalidation. A request remembers it when it starts, so an answer that was
// already on its way when a problem changed is not stored (it may be out of date).
export const problemLibraryGeneration = () => generation

export function getCached<T>(key: string): { data: T; age: number } | undefined {
  start()
  const entry = entries.get(key)
  if (!entry) return undefined
  const age = Date.now() - entry.at
  if (age >= TTL_MS) { entries.delete(key); return undefined }
  entries.delete(key)
  entries.set(key, entry) // now the most recently used
  return { data: entry.data as T, age }
}

export function putCached(key: string, data: unknown, startedInGeneration = generation) {
  start()
  if (startedInGeneration !== generation) return
  entries.delete(key)
  entries.set(key, { data, at: Date.now() })
  while (entries.size > MAX_ENTRIES) entries.delete(entries.keys().next().value as string)
  if (persistTimer === undefined) persistTimer = window.setTimeout(persist, 300)
}

// Call after any change to problems or editorials.
export function invalidateProblemLibrary() {
  start()
  drop()
  try { channel?.postMessage('invalidate') } catch { /* ignore */ }
}

// Which writes change what the library shows: importing problems, and adding, editing or deleting editorials.
export function affectsProblemLibrary(url: string) {
  return /^\/api\/(problems|editorials|admin\/import)(\/|\?|$)/.test(url)
}

// For tests: forget everything without telling other tabs.
export function resetProblemLibraryCache() {
  start()
  drop()
}
