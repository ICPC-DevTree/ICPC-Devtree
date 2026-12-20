import { useState } from 'react'
import { api } from '../api'
import { useFetch } from '../useFetch'

type Status = { enabled: boolean; botUsername: string | null; linked: boolean; optedOut: boolean }
type Code = { code: string; link: string; expiresInMinutes: number }

const card = 'card'
const button = 'btn btn-sm'

export default function TelegramPage() {
  const { data, error, loading, reload } = useFetch<Status>('/api/telegram')
  const [code, setCode] = useState<Code | null>(null)
  const [message, setMessage] = useState('')

  async function createCode() {
    setMessage('')
    try {
      setCode(await api.post<Code>('/api/telegram/link-code'))
    } catch (e) {
      setMessage((e as Error).message)
    }
  }

  async function unlink() {
    setMessage('')
    try {
      await api.post('/api/telegram/unlink')
      setCode(null)
      reload()
    } catch (e) {
      setMessage((e as Error).message)
    }
  }

  return (
    <div className="mx-auto max-w-2xl space-y-4">
      <h1 className="page-title">Daily problem on Telegram</h1>
      <p className="page-sub">
        One Codeforces problem a day, picked for your level and weak topics. Ask the bot for a hint
        or the editorial after you have tried it.
      </p>

      {loading && <p role="status">Loading…</p>}
      {error && <p role="alert" className="text-red-400">{error}</p>}

      {data && !data.enabled && (
        <div className={card}>The Telegram bot is not set up on this server. Ask the admin to enable it.</div>
      )}

      {data?.enabled && data.linked && (
        <div className={`${card} space-y-3`}>
          <p>Your account is linked to Telegram. {data.optedOut ? 'Daily problems are paused (send /resume to the bot).' : 'You get a problem every day.'}</p>
          <p className="text-xs text-slate-400">Commands: /today, /hint, /solution, /stop, /resume.</p>
          <button type="button" className={button} onClick={unlink}>Unlink Telegram</button>
        </div>
      )}

      {data?.enabled && !data.linked && (
        <div className={`${card} space-y-3`}>
          <button type="button" className={button} onClick={createCode}>Link Telegram</button>
          {code && (
            <div className="space-y-2 text-sm">
              <p>
                <a className="link" href={code.link} target="_blank" rel="noopener noreferrer">
                  Open @{data.botUsername}
                </a>{' '}
                and press Start. Or send the bot this message:
              </p>
              <p><code className="rounded-lg bg-slate-950 px-2 py-1 font-mono text-lg tracking-widest text-cyan-300">/start {code.code}</code></p>
              <p className="text-xs text-slate-400">
                The code works once and expires in {code.expiresInMinutes} minutes. Then
                <button type="button" className="ml-1 underline" onClick={() => reload()}>refresh this page</button>.
              </p>
            </div>
          )}
        </div>
      )}

      {message && <p role="alert" className="text-red-400">{message}</p>}
      <p className="text-xs text-slate-500">
        The bot only stores your Telegram chat id. Anyone who knows your link code can link their chat to
        your account for 15 minutes, so do not share it.
      </p>
    </div>
  )
}
