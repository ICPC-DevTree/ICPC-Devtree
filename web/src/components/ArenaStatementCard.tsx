import SafeMarkdown from './SafeMarkdown'

export type ArenaStatement = {
  label: string; title: string; timeLimitMs: number; memoryLimitMb: number
  statement: string; samples: { input: string; output: string }[]
}

const card = 'rounded-xl border border-slate-800 bg-slate-900/70 p-4 shadow-lg shadow-black/20'

// One problem as contestants see it. Shared by the contest page and by the import preview.
export default function ArenaStatementCard({ data, children }: { data: ArenaStatement; children?: React.ReactNode }) {
  return (
    <div className={`${card} min-w-0 space-y-3`}>
      <h2 className="text-xl font-semibold">{data.label}. {data.title}</h2>
      {children}
      <div className="flex gap-2 text-xs"><span className="rounded-full bg-slate-800 px-2.5 py-1">⏱ {data.timeLimitMs / 1000} s</span><span className="rounded-full bg-slate-800 px-2.5 py-1">💾 {data.memoryLimitMb} MB</span></div>
      <SafeMarkdown source={data.statement} />
      {data.samples.map((s, i) => (
        <div key={i} className="grid gap-2 sm:grid-cols-2">
          <div><div className="mb-1 text-xs font-medium text-slate-400">Sample {i + 1} input</div><pre className="overflow-x-auto rounded-md bg-slate-950 p-2 text-sm">{s.input}</pre></div>
          <div><div className="mb-1 text-xs font-medium text-slate-400">Sample {i + 1} output</div><pre className="overflow-x-auto rounded-md bg-slate-950 p-2 text-sm">{s.output}</pre></div>
        </div>
      ))}
    </div>
  )
}
