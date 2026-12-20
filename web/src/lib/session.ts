// Everything the browser keeps for one signed-in person, and when it must be dropped.
//
// - Cached API answers (useFetch, Problem Library) belong to the account that fetched them: they are dropped
//   whenever the signed-in account changes (sign-out, expiry, another account), in this tab and in the others.
// - Code drafts in the IDE (localStorage "ide:*") are dropped on sign-out and when a different account signs in.
//   They are kept when the same account comes back after its session simply ran out while the browser was closed,
//   so "remember me" keeps working.
import { clearFetchCache } from '../useFetch'
import { invalidateProblemLibrary, resetProblemLibraryCache } from './problemLibraryCache'

const OWNER_KEY = 'devtree.session.owner'
const CHANNEL = 'devtree-session'

export function clearIdeData() {
  try {
    const keys: string[] = []
    for (let i = 0; i < localStorage.length; i++) {
      const key = localStorage.key(i)
      if (key && key.startsWith('ide:')) keys.push(key)
    }
    keys.forEach((key) => localStorage.removeItem(key))
  } catch { /* storage unavailable: nothing was kept */ }
}

// Call when the signed-in account changes (prev/next are user ids; null = signed out).
// initial: the first answer after the page opened. That is not a change, so this tab's cached answers stay,
// unless the browser's last account was a different one.
export function onSessionUserChanged(prev: string | null, next: string | null, initial = false) {
  let owner: string | null = null
  try { owner = localStorage.getItem(OWNER_KEY) } catch { /* storage unavailable */ }
  const switched = next !== null && owner !== null && owner !== next

  if (!initial || switched) {
    clearFetchCache()
    if (prev !== null) invalidateProblemLibrary() // also tells the other tabs
    else resetProblemLibraryCache()
  }
  try {
    if (next === null) {
      if (prev !== null) { clearIdeData(); localStorage.removeItem(OWNER_KEY) }
      return
    }
    if (switched) clearIdeData()
    localStorage.setItem(OWNER_KEY, next)
  } catch { /* storage unavailable */ }
}

// One channel per tab: a message is delivered to the other tabs, not to the sender.
let channel: BroadcastChannel | undefined
function open() {
  try { channel ??= typeof BroadcastChannel === 'undefined' ? undefined : new BroadcastChannel(CHANNEL) } catch { /* no cross-tab messages */ }
  return channel
}

export function announceSessionChange() {
  try { open()?.postMessage('changed') } catch { /* ignore */ }
}

export function listenForSessionChange(callback: () => void): () => void {
  const ch = open()
  if (!ch) return () => {}
  const handler = () => callback()
  ch.addEventListener('message', handler)
  return () => ch.removeEventListener('message', handler)
}
