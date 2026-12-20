import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import SolveButton from './SolveButton'

const auth = vi.hoisted(() => ({ user: null as null | { id: string } }))
vi.mock('../auth', () => ({ useAuth: () => ({ user: auth.user }) }))

const calls: { method: string; url: string }[] = []
let solvedIds: number[] = []

beforeEach(() => {
  calls.length = 0
  solvedIds = []
  auth.user = { id: 'u1' }
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    calls.push({ method, url })
    if (url === '/api/auth/csrf') return new Response(JSON.stringify({ token: 't' }))
    if (url === '/api/progress/solved' && method === 'GET') return new Response(JSON.stringify(solvedIds))
    return new Response(null, { status: 204 })
  }))
})

const renderButton = () => render(<MemoryRouter><SolveButton problemId={7} /></MemoryRouter>)

describe('SolveButton', () => {
  it('asks signed-out visitors to sign in and calls nothing', () => {
    auth.user = null
    renderButton()
    expect(screen.getByRole('link', { name: /sign in/i })).toBeInTheDocument()
    expect(calls).toHaveLength(0)
  })

  it('marks a problem as solved with PUT and then lets the user undo it with DELETE', async () => {
    renderButton()
    const button = await screen.findByRole('button', { name: /mark as solved/i })
    await waitFor(() => expect(button).toBeEnabled())

    await userEvent.click(button)
    expect(await screen.findByRole('button', { name: /solved \(click to undo\)/i })).toHaveAttribute('aria-pressed', 'true')
    expect(calls).toContainEqual({ method: 'PUT', url: '/api/progress/solved/7' })

    await userEvent.click(screen.getByRole('button', { name: /undo/i }))
    expect(await screen.findByRole('button', { name: /mark as solved/i })).toHaveAttribute('aria-pressed', 'false')
    expect(calls).toContainEqual({ method: 'DELETE', url: '/api/progress/solved/7' })
  })

  it('starts in the solved state when the server already lists the problem', async () => {
    solvedIds = [7]
    renderButton()
    expect(await screen.findByRole('button', { name: /undo/i })).toBeInTheDocument()
  })
})
