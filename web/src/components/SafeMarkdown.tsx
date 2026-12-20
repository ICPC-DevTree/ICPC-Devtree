import Markdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import { isAllowedImage } from './StatementView'

// Markdown written by coaches. Raw HTML is never rendered and unsafe link protocols are stripped by react-markdown;
// images are limited to the same hosts as problem statements (the CSP blocks the rest anyway, this is the second layer).
export default function SafeMarkdown({ source }: { source: string }) {
  return (
    <div className="markdown">
      <Markdown
        remarkPlugins={[remarkGfm]}
        components={{
          img: ({ src, alt }) => typeof src === 'string' && isAllowedImage(src)
            ? <img src={src} alt={alt ?? ''} referrerPolicy="no-referrer" loading="lazy" decoding="async" />
            : null,
        }}
      >{source}</Markdown>
    </div>
  )
}
