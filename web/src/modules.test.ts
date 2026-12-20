import { describe, expect, it } from 'vitest'
import { modules } from './modules'

describe('modules', () => {
  it('has unique paths that start with a slash', () => {
    expect(new Set(modules.map((m) => m.path)).size).toBe(modules.length)
    for (const m of modules) expect(m.path.startsWith('/')).toBe(true)
  })

  it('keeps the coach dashboard coach-only and the problem library public', () => {
    expect(modules.find((m) => m.path === '/coach')!.access).toBe('coach')
    expect(modules.find((m) => m.path === '/problems')!.access).toBe('public')
  })
})
