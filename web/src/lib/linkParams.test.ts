import { describe, expect, it } from 'vitest'
import { readLinkParams } from './linkParams'

describe('readLinkParams', () => {
  it('reads values from the fragment', () => {
    const p = readLinkParams('#email=a%40b.com&token=abc_-1', '')
    expect(p.get('email')).toBe('a@b.com')
    expect(p.get('token')).toBe('abc_-1')
  })

  it('still reads older links that used a query string', () => {
    const p = readLinkParams('', '?userId=1&token=xyz')
    expect(p.get('userId')).toBe('1')
    expect(p.get('token')).toBe('xyz')
  })

  it('prefers the fragment and returns null for missing keys', () => {
    const p = readLinkParams('#token=new', '?token=old')
    expect(p.get('token')).toBe('new')
    expect(p.get('email')).toBeNull()
  })
})
