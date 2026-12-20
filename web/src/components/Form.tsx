import { useState, type FormEvent, type InputHTMLAttributes, type ReactNode } from 'react'

export function Field({ label, ...input }: { label: string } & InputHTMLAttributes<HTMLInputElement>) {
  return (
    <label className="block text-sm">
      <span className="mb-1 block text-slate-200">{label}</span>
      <input
        {...input}
        className="field w-full"
      />
    </label>
  )
}

// Runs onSubmit with the form values; shows its returned message or the error.
export function Form({ submit, onSubmit, children }: {
  submit: string
  onSubmit: (values: Record<string, string>) => Promise<string | void>
  children: ReactNode
}) {
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<{ ok: boolean; text: string } | null>(null)

  async function handle(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const values = Object.fromEntries(new FormData(e.currentTarget)) as Record<string, string>
    setBusy(true)
    setResult(null)
    try {
      const text = await onSubmit(values)
      if (text) setResult({ ok: true, text })
    } catch (error) {
      setResult({ ok: false, text: (error as Error).message })
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={handle} className="space-y-4">
      {children}
      <button
        disabled={busy}
        className="btn btn-cyan w-full"
      >
        {busy ? 'Please wait…' : submit}
      </button>
      {result && (
        <p role="alert" className={`text-sm ${result.ok ? 'text-emerald-400' : 'text-rose-400'}`}>{result.text}</p>
      )}
    </form>
  )
}

export function Card({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="mx-auto max-w-sm space-y-5 rounded-2xl border border-slate-800 bg-slate-900 p-6">
      <h1 className="text-2xl font-bold text-slate-100">{title}</h1>
      {children}
    </div>
  )
}
