import { render } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import SafeMarkdown from './SafeMarkdown'

describe('SafeMarkdown', () => {
  it('drops images from other hosts and keeps statement-site images', () => {
    const { container } = render(<SafeMarkdown source={'![a](https://evil.example/p.png) ![b](https://codeforces.com/x.png) ![c](http://codeforces.com/x.png)'} />)
    const srcs = [...container.querySelectorAll('img')].map((i) => i.getAttribute('src'))
    expect(srcs).toEqual(['https://codeforces.com/x.png'])
  })
  it('never renders raw HTML or javascript: links', () => {
    const { container } = render(<SafeMarkdown source={'<img src=x onerror=alert(1)> [x](javascript:alert(1))'} />)
    expect(container.querySelector('img')).toBeNull()
    expect(container.querySelector('a[href^="javascript"]')).toBeNull()
  })
})
