import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  affectsProblemLibrary, getCached, invalidateProblemLibrary, problemLibraryGeneration, putCached, TTL_MS,
} from './problemLibraryCache'

beforeEach(() => vi.useFakeTimers())
afterEach(() => vi.useRealTimers())

describe('problem library cache', () => {
  it('returns a page that was stored, with its age', () => {
    putCached('/api/problems?pageSize=20', { total: 3 })
    vi.advanceTimersByTime(5_000)
    expect(getCached('/api/problems?pageSize=20')).toEqual({ data: { total: 3 }, age: 5_000 })
  })

  it('forgets a page after the expiry time', () => {
    putCached('a', 1)
    vi.advanceTimersByTime(TTL_MS + 1)
    expect(getCached('a')).toBeUndefined()
  })

  it('is emptied by an invalidation', () => {
    putCached('a', 1)
    putCached('b', 2)
    invalidateProblemLibrary()
    expect(getCached('a')).toBeUndefined()
    expect(getCached('b')).toBeUndefined()
  })

  it('ignores an answer that was requested before the invalidation', () => {
    const started = problemLibraryGeneration()
    invalidateProblemLibrary()
    putCached('late', 1, started)
    expect(getCached('late')).toBeUndefined()
  })

  it('keeps only the most recently used pages', () => {
    for (let i = 0; i < 45; i++) putCached(`p${i}`, i)
    expect(getCached('p0')).toBeUndefined()
    expect(getCached('p44')?.data).toBe(44)
  })

  it('recognises the writes that change the library', () => {
    expect(affectsProblemLibrary('/api/admin/import/codeforces')).toBe(true)
    expect(affectsProblemLibrary('/api/problems/5/editorials')).toBe(true)
    expect(affectsProblemLibrary('/api/editorials/9')).toBe(true)
    expect(affectsProblemLibrary('/api/progress/solved/5')).toBe(false)
    expect(affectsProblemLibrary('/api/contests/1/problems')).toBe(false)
  })
})
