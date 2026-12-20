import { useEffect, useMemo, useState } from 'react'
import {
  binarySearchFrames, bfsFrames, dfsFrames, dijkstraFrames, sampleGraph, sortFrames, sortNames,
  type GraphFrame, type SearchFrame, type SortAlgo, type SortFrame,
} from '../visualizer/algorithms'

const button = 'btn btn-sm'
const input = 'field !py-1.5'
const MAX_ITEMS = 16

type Kind = SortAlgo | 'binary' | 'bfs' | 'dfs' | 'dijkstra'
const labels: Record<Kind, string> = { ...sortNames, binary: 'Binary search', bfs: 'Breadth-first search', dfs: 'Depth-first search', dijkstra: "Dijkstra's shortest paths" }
const groups: { name: string; kinds: Kind[] }[] = [
  { name: 'Sorting', kinds: ['bubble', 'insertion', 'selection', 'quick'] },
  { name: 'Searching', kinds: ['binary'] },
  { name: 'Graphs', kinds: ['bfs', 'dfs', 'dijkstra'] },
]
const complexity: Record<Kind, string> = {
  bubble: 'O(n²) time, O(1) memory.', insertion: 'O(n²) time, fast on nearly sorted input.', selection: 'O(n²) time, at most n swaps.',
  quick: 'O(n log n) on average, O(n²) in the worst case.', binary: 'O(log n): each step halves the range.',
  bfs: 'O(V + E). Finds the fewest edges from the start.', dfs: 'O(V + E). Goes as deep as possible before backing up.',
  dijkstra: 'O((V + E) log V) with a heap (this demo scans for the minimum). Needs non-negative weights.',
}

function randomValues(n = 10) { return Array.from({ length: n }, () => 1 + Math.floor(Math.random() * 40)) }

function parseList(text: string): number[] | string {
  const parts = text.split(/[\s,]+/).filter(Boolean)
  if (parts.length < 2 || parts.length > MAX_ITEMS) return `Enter 2 to ${MAX_ITEMS} numbers.`
  const nums = parts.map(Number)
  if (nums.some((n) => !Number.isInteger(n) || n < 1 || n > 99)) return 'Use whole numbers from 1 to 99.'
  return nums
}

// Frames are precomputed, so stepping back and changing speed never re-runs the algorithm.
function usePlayer(length: number, resetKey: string) {
  const [index, setIndex] = useState(0)
  const [playing, setPlaying] = useState(false)
  const [speed, setSpeed] = useState(5) // 1 slow .. 10 fast
  const last = length - 1

  useEffect(() => { setIndex(0); setPlaying(false) }, [resetKey])
  useEffect(() => {
    if (!playing) return
    if (index >= last) { setPlaying(false); return }
    const id = window.setTimeout(() => setIndex((i) => Math.min(i + 1, last)), 1100 - speed * 100)
    return () => window.clearTimeout(id)
  }, [playing, index, last, speed])

  return {
    index: Math.min(index, last), playing, speed, setSpeed,
    play: () => { if (index >= last) setIndex(0); setPlaying(true) },
    pause: () => setPlaying(false),
    step: () => { setPlaying(false); setIndex((i) => Math.min(i + 1, last)) },
    back: () => { setPlaying(false); setIndex((i) => Math.max(i - 1, 0)) },
    reset: () => { setPlaying(false); setIndex(0) },
    seek: (i: number) => { setPlaying(false); setIndex(i) },
  }
}

function Controls({ p, length }: { p: ReturnType<typeof usePlayer>; length: number }) {
  return (
    <div className="card flex flex-wrap items-center gap-2 !p-3">
      <button type="button" className={button} onClick={p.reset} disabled={p.index === 0}>Reset</button>
      <button type="button" className={button} onClick={p.back} disabled={p.index === 0}>Back</button>
      {p.playing
        ? <button type="button" className={button} onClick={p.pause}>Pause</button>
        : <button type="button" className={`${button} btn-primary`} onClick={p.play}>{p.index >= length - 1 ? 'Replay' : 'Play'}</button>}
      <button type="button" className={button} onClick={p.step} disabled={p.index >= length - 1}>Step</button>
      <label className="ml-2 flex items-center gap-2 text-sm">Speed
        <input type="range" min={1} max={10} value={p.speed} onChange={(e) => p.setSpeed(Number(e.target.value))} aria-label="Speed" />
      </label>
      <label className="flex items-center gap-2 text-sm">Step
        <input type="range" min={0} max={length - 1} value={p.index} onChange={(e) => p.seek(Number(e.target.value))} aria-label="Step position" />
        <span className="tabular-nums text-slate-400">{p.index + 1} / {length}</span>
      </label>
    </div>
  )
}

function Legend({ items }: { items: [string, string, string][] }) {
  return (
    <ul className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-slate-300">
      {items.map(([symbol, cls, text]) => <li key={text} className="flex items-center gap-1"><span className={`inline-block h-3 w-3 rounded-sm ${cls}`} />{symbol} {text}</li>)}
    </ul>
  )
}

function Bars({ values, cls, mark, extra }: { values: number[]; cls: (i: number) => string; mark: (i: number) => string; extra?: (i: number) => string }) {
  const w = 44, h = 190, max = Math.max(1, ...values)
  return (
    <svg viewBox={`0 0 ${Math.max(values.length, 1) * w} ${h + 44}`} className="card mx-auto w-full max-w-3xl !p-4" role="img" aria-label={`Array: ${values.join(', ')}`}>
      {values.map((v, i) => {
        const bh = Math.max(6, (v / max) * h)
        return (
          <g key={i} className={extra?.(i)}>
            <rect x={i * w + 5} y={h - bh + 16} width={w - 10} height={bh} rx={3} className={cls(i)} />
            <text x={i * w + w / 2} y={h - bh + 11} textAnchor="middle" className="fill-slate-200 text-[11px]">{v}</text>
            <text x={i * w + w / 2} y={h + 34} textAnchor="middle" className="fill-slate-300 text-[13px]">{mark(i)}</text>
          </g>
        )
      })}
    </svg>
  )
}

function SortView({ algo, values }: { algo: SortAlgo; values: number[] }) {
  const frames = useMemo(() => sortFrames(algo, values), [algo, values])
  const p = usePlayer(frames.length, algo + values.join())
  const f: SortFrame = frames[p.index]
  const cls = (i: number) =>
    f.swap.includes(i) ? 'fill-rose-500' : f.compare.includes(i) ? 'fill-amber-400' : f.pivot === i ? 'fill-violet-500'
      : f.sorted.includes(i) ? 'fill-emerald-500' : 'fill-cyan-400'
  const mark = (i: number) => (f.swap.includes(i) ? '⇄' : f.compare.includes(i) ? '?' : f.pivot === i ? 'P' : f.sorted.includes(i) ? '✓' : '')
  return (
    <div className="space-y-3">
      <Controls p={p} length={frames.length} />
      <Bars values={f.values} cls={cls} mark={mark} />
      <Legend items={[['?', 'bg-amber-400', 'comparing'], ['⇄', 'bg-rose-500', 'swapped'], ['P', 'bg-violet-500', 'pivot'], ['✓', 'bg-emerald-500', 'in final place'], ['', 'bg-cyan-400', 'not sorted yet']]} />
      <Note text={f.note} />
    </div>
  )
}

function SearchView({ values, target }: { values: number[]; target: number }) {
  const frames: SearchFrame[] = useMemo(() => binarySearchFrames(values, target), [values, target])
  const p = usePlayer(frames.length, values.join() + target)
  const f = frames[p.index]
  const inRange = (i: number) => i >= f.lo && i <= f.hi
  const cls = (i: number) => (f.found === i ? 'fill-emerald-500' : f.mid === i ? 'fill-amber-400' : inRange(i) ? 'fill-cyan-400' : 'fill-slate-700')
  const mark = (i: number) => (f.found === i ? '✓' : f.mid === i ? 'mid' : i === f.lo && f.lo <= f.hi ? 'lo' : i === f.hi && f.lo <= f.hi ? 'hi' : '')
  return (
    <div className="space-y-3">
      <Controls p={p} length={frames.length} />
      <Bars values={values} cls={cls} mark={mark} />
      <Legend items={[['mid', 'bg-amber-400', 'item being checked'], ['✓', 'bg-emerald-500', 'found'], ['', 'bg-cyan-400', 'still possible'], ['', 'bg-slate-700', 'ruled out']]} />
      <Note text={f.note} />
    </div>
  )
}

function GraphView({ kind, start }: { kind: 'bfs' | 'dfs' | 'dijkstra'; start: number }) {
  const frames: GraphFrame[] = useMemo(
    () => (kind === 'bfs' ? bfsFrames(sampleGraph, start) : kind === 'dfs' ? dfsFrames(sampleGraph, start) : dijkstraFrames(sampleGraph, start)),
    [kind, start],
  )
  const p = usePlayer(frames.length, kind + start)
  const f = frames[p.index]
  const g = sampleGraph
  const inTree = (a: number, b: number) => f.tree.some(([x, y]) => (x === a && y === b) || (x === b && y === a))
  const isEdge = (a: number, b: number) => !!f.edge && ((f.edge[0] === a && f.edge[1] === b) || (f.edge[0] === b && f.edge[1] === a))
  const fill = (i: number) =>
    f.current === i ? 'fill-amber-400' : f.visited.includes(i) ? 'fill-emerald-500' : f.frontier.includes(i) ? 'fill-sky-500' : 'fill-slate-700'
  const frontierName = kind === 'bfs' ? 'Queue' : kind === 'dfs' ? 'Path (stack)' : 'Open nodes'
  return (
    <div className="space-y-3">
      <Controls p={p} length={frames.length} />
      <svg viewBox="0 0 660 210" className="card mx-auto w-full max-w-3xl !p-4" role="img" aria-label="Sample graph with 8 nodes">
        {g.edges.map((e) => {
          const a = g.nodes[e.a], b = g.nodes[e.b]
          const hot = isEdge(e.a, e.b), tree = inTree(e.a, e.b)
          return (
            <g key={`${e.a}-${e.b}`}>
              <line x1={a.x} y1={a.y} x2={b.x} y2={b.y} className={hot ? 'stroke-amber-400' : tree ? 'stroke-emerald-400' : 'stroke-slate-600'} strokeWidth={hot ? 5 : tree ? 4 : 2} strokeDasharray={hot ? '6 4' : undefined} />
              <text x={(a.x + b.x) / 2} y={(a.y + b.y) / 2 - 5} textAnchor="middle" className="fill-slate-300 text-[12px]">{e.w}</text>
            </g>
          )
        })}
        {g.nodes.map((n, i) => (
          <g key={n.label}>
            <circle cx={n.x} cy={n.y} r={18} className={`${fill(i)} ${f.current === i ? 'stroke-white' : 'stroke-slate-900'}`} strokeWidth={f.current === i ? 3 : 1} />
            <text x={n.x} y={n.y + 5} textAnchor="middle" className="fill-slate-950 text-[14px] font-semibold">{n.label}</text>
            {f.dist && <text x={n.x} y={n.y + 34} textAnchor="middle" className="fill-slate-200 text-[12px]">{f.dist[i] === null ? '∞' : f.dist[i]}</text>}
          </g>
        ))}
      </svg>
      <Legend items={[['', 'bg-amber-400', 'current'], ['', 'bg-emerald-500', kind === 'dijkstra' ? 'settled' : 'visited'], ['', 'bg-sky-500', kind === 'dfs' ? 'on the path' : 'waiting'], ['', 'bg-slate-700', 'not reached']]} />
      <p className="text-sm text-slate-300">{frontierName}: {f.frontier.length ? f.frontier.map((i) => g.nodes[i].label).join(', ') : 'empty'}</p>
      {f.dist && <p className="text-xs text-slate-400">Numbers under nodes are the best known distance from the start. Numbers on edges are weights.</p>}
      <Note text={f.note} />
    </div>
  )
}

// aria-live so screen readers hear each step.
function Note({ text }: { text: string }) {
  return <p role="status" aria-live="polite" className="card min-h-[3rem] !p-3 text-sm">{text}</p>
}

export default function Visualizer() {
  const [kind, setKind] = useState<Kind>('bubble')
  const [values, setValues] = useState<number[]>(() => randomValues())
  const [text, setText] = useState(values.join(', '))
  const [error, setError] = useState('')
  const [target, setTarget] = useState(() => values[0])
  const [start, setStart] = useState(0)

  const isSort = ['bubble', 'insertion', 'selection', 'quick'].includes(kind)
  const isGraph = kind === 'bfs' || kind === 'dfs' || kind === 'dijkstra'
  const shown = useMemo(() => (kind === 'binary' ? [...values].sort((a, b) => a - b) : values), [kind, values])

  function apply(next: number[]) {
    setValues(next); setText(next.join(', ')); setError('')
    if (!next.includes(target)) setTarget(next[Math.floor(Math.random() * next.length)])
  }
  function submit(e: React.FormEvent) {
    e.preventDefault()
    const r = parseList(text)
    if (typeof r === 'string') setError(r); else apply(r)
  }

  return (
    <div className="space-y-4">
      <h1 className="page-title">Algorithm Visualizer</h1>
      <p className="text-sm text-slate-400">Runs entirely in your browser. Pick an algorithm, press Play, or step through one move at a time.</p>

      <div className="space-y-2">
        {groups.map((gr) => (
          <div key={gr.name} className="flex flex-wrap items-center gap-2">
            <span className="w-20 eyebrow">{gr.name}</span>
            {gr.kinds.map((k) => (
              <button key={k} type="button" aria-pressed={kind === k} onClick={() => setKind(k)}
                className={`btn btn-sm ${kind === k ? 'btn-primary' : ''}`}>{labels[k]}</button>
            ))}
          </div>
        ))}
      </div>
      <p className="text-sm text-slate-300"><span className="chip mr-2 font-mono">{labels[kind]}</span>{complexity[kind]}</p>

      {!isGraph && (
        <form onSubmit={submit} className="flex flex-wrap items-end gap-3">
          <label className="text-sm">Numbers (2 to {MAX_ITEMS}, from 1 to 99)<br />
            <input className={`${input} w-72`} value={text} onChange={(e) => setText(e.target.value)} aria-invalid={!!error} />
          </label>
          <button className={button} type="submit">Use these</button>
          <button className={button} type="button" onClick={() => apply(randomValues(6 + Math.floor(Math.random() * 8)))}>Random</button>
          {kind === 'binary' && (
            <label className="text-sm">Target<br />
              <input className={`${input} w-24`} type="number" min={1} max={99} value={target} onChange={(e) => setTarget(Number(e.target.value))} />
            </label>
          )}
        </form>
      )}
      {isGraph && (
        <label className="flex items-center gap-2 text-sm">Start at
          <select className={input} value={start} onChange={(e) => setStart(Number(e.target.value))}>
            {sampleGraph.nodes.map((n, i) => <option key={n.label} value={i}>{n.label}</option>)}
          </select>
        </label>
      )}
      {error && <p role="alert" className="text-sm text-red-400">{error}</p>}

      {isSort && <SortView algo={kind as SortAlgo} values={values} />}
      {kind === 'binary' && <SearchView values={shown} target={target} />}
      {isGraph && <GraphView kind={kind} start={start} />}
    </div>
  )
}
