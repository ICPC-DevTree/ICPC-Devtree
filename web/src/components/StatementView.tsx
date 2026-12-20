import DOMPurify from 'dompurify'
import renderMathInElement from 'katex/contrib/auto-render'
import 'katex/dist/katex.min.css'
import { useEffect, useMemo, useRef } from 'react'

// Statement images may only come from the problem sites the server fetches statements from.
// Keep this list in step with img-src in deploy/caddy/Caddyfile and SecurityHeadersMiddleware.cs.
const IMAGE_HOSTS = ['codeforces.com', 'kattis.com']

export function isAllowedImage(src: string): boolean {
  const value = src.trim()
  if (/^data:image\/(png|jpeg|gif|webp);base64,[a-z0-9+/=]+$/i.test(value)) return true
  try {
    const url = new URL(value)
    return url.protocol === 'https:' && !url.username && !url.password && !url.port
      && IMAGE_HOSTS.some((h) => url.hostname === h || url.hostname.endsWith('.' + h))
  } catch { return false }
}

// One private DOMPurify instance with its own hooks, so nothing else on the page changes how this one behaves.
const purify = DOMPurify(window)

purify.addHook('uponSanitizeAttribute', (node, data) => {
  if (node.tagName !== 'IMG' || data.attrName !== 'src') return
  if (data.attrValue.trim().startsWith('//')) data.attrValue = 'https:' + data.attrValue.trim() // protocol-relative: always https
  if (!isAllowedImage(data.attrValue)) data.keepAttr = false
})
purify.addHook('afterSanitizeAttributes', (node) => {
  if (node.tagName === 'A') { node.setAttribute('target', '_blank'); node.setAttribute('rel', 'noopener noreferrer nofollow') }
  if (node.tagName === 'IMG') {
    if (!node.getAttribute('src')) { node.remove(); return }
    node.setAttribute('referrerpolicy', 'no-referrer')
    node.setAttribute('loading', 'lazy')
    node.setAttribute('decoding', 'async')
  }
})

// The server only forwards the statement block of a known problem site; it is cleaned again here before it is shown.
// This is the only place where HTML from outside is put into the page.
export function cleanHtml(html: string): string {
  return purify.sanitize(html, {
    USE_PROFILES: { html: true },
    FORBID_TAGS: ['style', 'form', 'input', 'button', 'textarea', 'select', 'iframe', 'object', 'embed', 'base', 'link', 'meta', 'svg', 'math'],
    FORBID_ATTR: ['style', 'srcset', 'formaction', 'action', 'ping'],
    ALLOW_DATA_ATTR: false,
    ALLOWED_URI_REGEXP: /^(?:https?:|mailto:|#)/i,
    SANITIZE_NAMED_PROPS: true,
  })
}

export default function StatementView({ html }: { html: string }) {
  const clean = useMemo(() => cleanHtml(html), [html])
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!ref.current) return
    // Codeforces writes maths as $$$x$$$ (inline) and $$$$$$x$$$$$$ (display).
    renderMathInElement(ref.current, {
      delimiters: [{ left: '$$$$$$', right: '$$$$$$', display: true }, { left: '$$$', right: '$$$', display: false }],
      throwOnError: false,
    })
  }, [clean])
  return <div ref={ref} className="statement" dangerouslySetInnerHTML={{ __html: clean }} />
}
