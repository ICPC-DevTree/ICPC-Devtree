import { afterEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError, errorMessage } from './api'

function reply(status: number, body?: unknown) {
  return Promise.resolve(new Response(body === undefined ? null : JSON.stringify(body), { status }))
}

afterEach(() => vi.unstubAllGlobals())

describe('errorMessage', () => {
  it('joins validation errors', () => {
    expect(errorMessage(400, { errors: { A: ['one.'], B: ['two.'] } })).toBe('one. two.')
  })
  it('uses the problem title, then a generic text', () => {
    expect(errorMessage(409, { title: 'Could not save.' })).toBe('Could not save.')
    expect(errorMessage(500, undefined)).toBe('Something went wrong. Try again.')
  })
  it('always explains rate limiting the same way', () => {
    expect(errorMessage(429, { title: 'anything' })).toMatch(/Too many attempts/)
  })
})

describe('api client', () => {
  it('does not send a CSRF token on GET', async () => {
    const fetchMock = vi.fn(() => reply(200, { ok: true }))
    vi.stubGlobal('fetch', fetchMock)
    await api.get('/api/problems')
    expect(fetchMock).toHaveBeenCalledTimes(1)
    const init = (fetchMock.mock.calls[0] as unknown as [string, RequestInit])[1]
    expect(init.headers).not.toHaveProperty('X-CSRF-TOKEN')
  })

  it('fetches a fresh CSRF token and sends it on every write', async () => {
    const fetchMock = vi.fn((url: string) => (url === '/api/auth/csrf' ? reply(200, { token: 'abc' }) : reply(204)))
    vi.stubGlobal('fetch', fetchMock)
    await api.put('/api/progress/solved/5')
    await api.delete('/api/progress/solved/5')
    const writes = fetchMock.mock.calls.filter(([url]) => url !== '/api/auth/csrf')
    expect(writes).toHaveLength(2)
    for (const call of writes) {
      const init = (call as unknown as [string, RequestInit])[1]
      expect((init.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('abc')
    }
  })

  it('throws an ApiError carrying the status', async () => {
    vi.stubGlobal('fetch', vi.fn(() => reply(403, { title: 'Forbidden' })))
    await expect(api.get('/api/coach/roster')).rejects.toMatchObject({ status: 403, message: 'Forbidden' })
    await expect(api.get('/api/coach/roster')).rejects.toBeInstanceOf(ApiError)
  })
})
