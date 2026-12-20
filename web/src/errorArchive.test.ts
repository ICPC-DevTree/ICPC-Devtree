import { describe, expect, it } from 'vitest'
import { byCode, errors } from './errorArchive'

describe('error archive', () => {
  it('covers the five verdicts from the plan: WA, TLE, RTE, MLE, CE', () => {
    expect(errors.map((e) => e.short).sort()).toEqual(['CE', 'MLE', 'RTE', 'TLE', 'WA'])
  })

  it('has unique codes that can be looked up', () => {
    expect(new Set(errors.map((e) => e.code)).size).toBe(errors.length)
    for (const e of errors) expect(byCode[e.code]).toBe(e)
  })

  it('every page has causes, a checklist and at least one example', () => {
    for (const e of errors) {
      expect(e.causes.length, e.code).toBeGreaterThan(0)
      expect(e.checklist.length, e.code).toBeGreaterThan(0)
      expect(e.examples.length, e.code).toBeGreaterThan(0)
    }
  })
})
