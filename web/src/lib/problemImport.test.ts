import { describe, expect, it } from 'vitest'
import { composeStatement } from './problemImport'

const empty = { statement: '', inputDescription: '', outputDescription: '', constraints: '' }

describe('composeStatement', () => {
  it('keeps a manual statement as it is', () => {
    expect(composeStatement({ ...empty, statement: '  Add two numbers.  ' })).toBe('Add two numbers.')
  })

  it('joins the imported parts in reading order and skips empty ones', () => {
    const text = composeStatement({ statement: 'Story.', inputDescription: 'Two ints.', outputDescription: '', constraints: '1 <= n <= 10' })
    expect(text).toBe('Story.\n\n## Input\n\nTwo ints.\n\n## Constraints\n\n1 <= n <= 10')
  })

  it('adds the original link when the problem was imported', () => {
    const text = composeStatement({ ...empty, statement: 'Story.', url: 'https://codeforces.com/problemset/problem/4/A', platform: 'Codeforces' })
    expect(text).toContain('Original problem on Codeforces: https://codeforces.com/problemset/problem/4/A')
  })

  it('still gives a non-empty statement when the platform provided nothing', () => {
    expect(composeStatement({ ...empty, url: 'https://codeforces.com/x', platform: 'Codeforces' }).length).toBeGreaterThan(0)
  })
})
