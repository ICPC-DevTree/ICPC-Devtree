// Pure step generators: each algorithm returns every frame up front, so the player can
// step forwards and backwards, pause, and change speed without re-running anything.

export type SortFrame = {
  values: number[]
  compare: number[]
  swap: number[]
  pivot: number | null
  sorted: number[]
  note: string
}

export type SortAlgo = 'bubble' | 'insertion' | 'selection' | 'quick'

export const sortNames: Record<SortAlgo, string> = {
  bubble: 'Bubble sort',
  insertion: 'Insertion sort',
  selection: 'Selection sort',
  quick: 'Quick sort',
}

export function sortFrames(algo: SortAlgo, input: number[]): SortFrame[] {
  const a = [...input]
  const frames: SortFrame[] = []
  let sorted: number[] = []
  const push = (note: string, compare: number[] = [], swap: number[] = [], pivot: number | null = null) =>
    frames.push({ values: [...a], compare, swap, pivot, sorted: [...sorted], note })
  const swap = (i: number, j: number) => { [a[i], a[j]] = [a[j], a[i]] }
  const n = a.length

  push('Start.')
  if (algo === 'bubble') {
    for (let i = 0; i < n - 1; i++) {
      for (let j = 0; j < n - 1 - i; j++) {
        push(`Compare ${a[j]} and ${a[j + 1]}.`, [j, j + 1])
        if (a[j] > a[j + 1]) {
          swap(j, j + 1)
          push(`${a[j + 1]} is bigger, so swap them.`, [], [j, j + 1])
        }
      }
      sorted = [...sorted, n - 1 - i]
      push(`${a[n - 1 - i]} is in its final place.`)
    }
  } else if (algo === 'insertion') {
    if (n > 0) sorted = [0]
    for (let i = 1; i < n; i++) {
      for (let j = i; j > 0; j--) {
        push(`Compare ${a[j - 1]} and ${a[j]}.`, [j - 1, j])
        if (a[j - 1] <= a[j]) break
        swap(j - 1, j)
        push(`Move ${a[j - 1]} one step left.`, [], [j - 1, j])
      }
      sorted = Array.from({ length: i + 1 }, (_, k) => k)
      push(`The first ${i + 1} items are sorted.`)
    }
  } else if (algo === 'selection') {
    for (let i = 0; i < n - 1; i++) {
      let min = i
      for (let j = i + 1; j < n; j++) {
        push(`Compare ${a[j]} with the smallest so far, ${a[min]}.`, [j, min])
        if (a[j] < a[min]) min = j
      }
      if (min !== i) {
        swap(i, min)
        push(`Put the smallest, ${a[i]}, at position ${i + 1}.`, [], [i, min])
      }
      sorted = [...sorted, i]
      push(`Position ${i + 1} is final.`)
    }
  } else {
    const done = new Set<number>()
    const mark = () => { sorted = [...done].sort((x, y) => x - y) }
    const quick = (lo: number, hi: number) => {
      if (lo > hi) return
      if (lo === hi) { done.add(lo); mark(); push(`${a[lo]} is alone, so it is in place.`); return }
      const pivot = a[hi]
      let store = lo
      push(`Pivot is ${pivot} (last item of this part).`, [], [], hi)
      for (let j = lo; j < hi; j++) {
        push(`Compare ${a[j]} with pivot ${pivot}.`, [j], [], hi)
        if (a[j] < pivot) {
          if (store !== j) { swap(store, j); push(`${a[store]} is smaller than the pivot, move it left.`, [], [store, j], hi) }
          store++
        }
      }
      swap(store, hi)
      done.add(store); mark()
      push(`Place the pivot ${pivot} at its final position.`, [], store === hi ? [] : [store, hi])
      quick(lo, store - 1)
      quick(store + 1, hi)
    }
    quick(0, n - 1)
  }
  sorted = Array.from({ length: n }, (_, k) => k)
  push('Sorted.')
  return frames
}

export type SearchFrame = { lo: number; hi: number; mid: number | null; found: number | null; note: string }

export function binarySearchFrames(sortedValues: number[], target: number): SearchFrame[] {
  const frames: SearchFrame[] = []
  let lo = 0, hi = sortedValues.length - 1
  frames.push({ lo, hi, mid: null, found: null, note: `Look for ${target} in the sorted list.` })
  while (lo <= hi) {
    const mid = lo + Math.floor((hi - lo) / 2)
    const v = sortedValues[mid]
    frames.push({ lo, hi, mid, found: null, note: `Middle is item ${mid + 1}, value ${v}.` })
    if (v === target) {
      frames.push({ lo, hi, mid, found: mid, note: `${v} equals ${target}. Found at item ${mid + 1}.` })
      return frames
    }
    if (v < target) {
      lo = mid + 1
      frames.push({ lo, hi, mid: null, found: null, note: `${v} is smaller than ${target}, so drop the left half.` })
    } else {
      hi = mid - 1
      frames.push({ lo, hi, mid: null, found: null, note: `${v} is bigger than ${target}, so drop the right half.` })
    }
  }
  frames.push({ lo, hi, mid: null, found: null, note: `The range is empty. ${target} is not in the list.` })
  return frames
}

export type GraphNode = { label: string; x: number; y: number }
export type GraphEdge = { a: number; b: number; w: number }
export type Graph = { nodes: GraphNode[]; edges: GraphEdge[] }

export type GraphFrame = {
  visited: number[]
  current: number | null
  frontier: number[]
  edge: [number, number] | null
  tree: [number, number][]
  dist: (number | null)[] | null
  note: string
}

export const sampleGraph: Graph = {
  nodes: [
    { label: 'A', x: 60, y: 60 }, { label: 'B', x: 200, y: 30 }, { label: 'C', x: 200, y: 140 },
    { label: 'D', x: 340, y: 60 }, { label: 'E', x: 340, y: 170 }, { label: 'F', x: 480, y: 30 },
    { label: 'G', x: 480, y: 130 }, { label: 'H', x: 600, y: 90 },
  ],
  edges: [
    { a: 0, b: 1, w: 4 }, { a: 0, b: 2, w: 2 }, { a: 1, b: 2, w: 1 }, { a: 1, b: 3, w: 5 },
    { a: 2, b: 3, w: 8 }, { a: 2, b: 4, w: 10 }, { a: 3, b: 4, w: 2 }, { a: 3, b: 5, w: 6 },
    { a: 4, b: 6, w: 3 }, { a: 5, b: 6, w: 1 }, { a: 5, b: 7, w: 5 }, { a: 6, b: 7, w: 2 },
  ],
}

function adjacency(g: Graph) {
  const adj: { to: number; w: number }[][] = g.nodes.map(() => [])
  for (const e of g.edges) { adj[e.a].push({ to: e.b, w: e.w }); adj[e.b].push({ to: e.a, w: e.w }) }
  adj.forEach((l) => l.sort((x, y) => x.to - y.to))
  return adj
}

export function bfsFrames(g: Graph, start: number): GraphFrame[] {
  const adj = adjacency(g), L = (i: number) => g.nodes[i].label
  const frames: GraphFrame[] = []
  const visited: number[] = [], seen = new Set([start]), tree: [number, number][] = []
  const queue = [start]
  const push = (note: string, current: number | null, edge: [number, number] | null = null) =>
    frames.push({ visited: [...visited], current, frontier: [...queue], edge, tree: [...tree], dist: null, note })
  push(`Start at ${L(start)}: put it in the queue.`, null)
  while (queue.length) {
    const u = queue.shift()!
    visited.push(u)
    push(`Take ${L(u)} from the front of the queue.`, u)
    for (const { to } of adj[u]) {
      if (seen.has(to)) { push(`${L(to)} was already seen, skip.`, u, [u, to]); continue }
      seen.add(to); queue.push(to); tree.push([u, to])
      push(`Found ${L(to)} from ${L(u)}: add it to the back of the queue.`, u, [u, to])
    }
  }
  push(`Queue is empty. Visit order: ${visited.map(L).join(', ')}.`, null)
  return frames
}

export function dfsFrames(g: Graph, start: number): GraphFrame[] {
  const adj = adjacency(g), L = (i: number) => g.nodes[i].label
  const frames: GraphFrame[] = []
  const visited: number[] = [], seen = new Set<number>(), tree: [number, number][] = []
  const path: number[] = []
  const push = (note: string, current: number | null, edge: [number, number] | null = null) =>
    frames.push({ visited: [...visited], current, frontier: [...path], edge, tree: [...tree], dist: null, note })
  const visit = (u: number) => {
    seen.add(u); visited.push(u); path.push(u)
    push(`Enter ${L(u)}.`, u)
    for (const { to } of adj[u]) {
      if (seen.has(to)) { push(`${L(to)} was already seen, skip.`, u, [u, to]); continue }
      tree.push([u, to])
      push(`Go deeper: ${L(u)} to ${L(to)}.`, u, [u, to])
      visit(to)
      push(`Back at ${L(u)}.`, u)
    }
    path.pop()
    if (path.length) push(`${L(u)} is finished, go back.`, path[path.length - 1])
  }
  push(`Start at ${L(start)}.`, null)
  visit(start)
  push(`Done. Visit order: ${visited.map(L).join(', ')}.`, null)
  return frames
}

export function dijkstraFrames(g: Graph, start: number): GraphFrame[] {
  const adj = adjacency(g), L = (i: number) => g.nodes[i].label
  const n = g.nodes.length
  const dist: (number | null)[] = Array(n).fill(null), prev: (number | null)[] = Array(n).fill(null)
  const settled: number[] = [], done = new Set<number>()
  const frames: GraphFrame[] = []
  const treeEdges = (): [number, number][] => prev.flatMap((p, i) => (p === null ? [] : [[p, i] as [number, number]]))
  const open = () => dist.flatMap((d, i) => (d !== null && !done.has(i) ? [i] : []))
  const push = (note: string, current: number | null, edge: [number, number] | null = null) =>
    frames.push({ visited: [...settled], current, frontier: open(), edge, tree: treeEdges(), dist: [...dist], note })
  dist[start] = 0
  push(`Distance to ${L(start)} is 0. Every other distance is unknown (infinity).`, null)
  for (;;) {
    let u = -1
    for (const i of open()) if (u === -1 || dist[i]! < dist[u]! || (dist[i] === dist[u] && i < u)) u = i
    if (u === -1) break
    done.add(u); settled.push(u)
    push(`Pick ${L(u)}: the closest node not settled yet (distance ${dist[u]}). Its distance is final.`, u)
    for (const { to, w } of adj[u]) {
      if (done.has(to)) continue
      const candidate = dist[u]! + w
      if (dist[to] === null || candidate < dist[to]!) {
        const old = dist[to]
        dist[to] = candidate; prev[to] = u
        push(`${L(u)} to ${L(to)} costs ${w}: ${candidate} beats ${old === null ? 'unknown' : old}. Update.`, u, [u, to])
      } else {
        push(`${L(u)} to ${L(to)} costs ${w}: ${candidate} is not better than ${dist[to]}. Keep.`, u, [u, to])
      }
    }
  }
  push('All reachable nodes are settled. The highlighted edges are the shortest paths from the start.', null)
  return frames
}
