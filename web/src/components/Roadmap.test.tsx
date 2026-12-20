import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, describe, expect, it, vi } from 'vitest'
import Roadmap, { safeHref, type RoadmapData } from './Roadmap'

const data: RoadmapData = {
  source: 'sql',
  degraded: true,
  nextTopic: 'dp',
  reason: 'You have solved 1 in dp.',
  topics: [
    { topic: 'implementation', solved: 5, unlocked: true, covered: true, prerequisites: [], missing: [] },
    { topic: 'dp', solved: 1, unlocked: true, covered: false, prerequisites: ['implementation'], missing: [] },
    { topic: 'shortest paths', solved: 0, unlocked: false, covered: false, prerequisites: ['graphs'], missing: ['graphs'] },
  ],
  problems: [{ id: 1, source: 'Codeforces', externalId: '1A', title: 'Watermelon', year: null, rating: 800, statementUrl: 'https://x', tags: ['dp'], hasEditorial: false }],
}

function stub(routes: Record<string, () => Response>) {
  vi.stubGlobal('fetch', vi.fn(async (url: string) => (routes[url] ?? (() => new Response(null, { status: 404 })))()))
}

afterEach(() => vi.unstubAllGlobals())

describe('safeHref', () => {
  it('allows only http and https', () => {
    expect(safeHref('https://cp-algorithms.com/')).toBe('https://cp-algorithms.com/')
    expect(safeHref('javascript:alert(1)')).toBeNull()
    expect(safeHref('data:text/html,hi')).toBeNull()
    expect(safeHref('not a url')).toBeNull()
  })
})

describe('Roadmap', () => {
  it('shows the next topic, the fallback badge, the locked topics and what they need', async () => {
    stub({ '/api/roadmap': () => new Response(JSON.stringify(data)) })
    render(<MemoryRouter><Roadmap /></MemoryRouter>)
    expect(await screen.findByText('Fallback (graph is down)')).toBeInTheDocument()
    expect(screen.getAllByText('dp').length).toBeGreaterThan(0)
    expect(screen.getByRole('link', { name: 'Watermelon' })).toHaveAttribute('href', '/problems/1')
    expect(screen.getByText(/locked/)).toBeInTheDocument()
    expect(screen.getByText('Needs: graphs')).toBeInTheDocument()
  })

  it('loads learning resources on demand and drops unsafe links', async () => {
    stub({
      '/api/roadmap': () => new Response(JSON.stringify(data)),
      '/api/resources?topic=dp': () => new Response(JSON.stringify([
        { title: 'DP intro', url: 'https://example.com/dp', source: 'example.com' },
        { title: 'Evil', url: 'javascript:alert(1)', source: 'x' },
      ])),
    })
    render(<MemoryRouter><Roadmap /></MemoryRouter>)
    await userEvent.click(await screen.findByRole('button', { name: 'Learn dp' }))
    expect(await screen.findByRole('link', { name: 'DP intro' })).toHaveAttribute('href', 'https://example.com/dp')
    expect(screen.queryByText('Evil')).not.toBeInTheDocument()
  })

  it('shows an error state when the API fails', async () => {
    stub({ '/api/roadmap': () => new Response(JSON.stringify({ title: 'Boom' }), { status: 500 }) })
    render(<MemoryRouter><Roadmap /></MemoryRouter>)
    expect(await screen.findByRole('alert')).toHaveTextContent('Boom')
  })
})
