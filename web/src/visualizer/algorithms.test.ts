import { describe, expect, it } from 'vitest'
import { bfsFrames, binarySearchFrames, dfsFrames, dijkstraFrames, sampleGraph, sortFrames, type SortAlgo } from './algorithms'

const input = [5, 2, 9, 1, 5, 6, 0, -3]
const expected = [...input].sort((a, b) => a - b)

describe('sortFrames', () => {
  it.each(['bubble', 'insertion', 'selection', 'quick'] as SortAlgo[])('%s ends sorted and keeps every value', (algo) => {
    const frames = sortFrames(algo, input)
    expect(frames.at(-1)!.values).toEqual(expected)
    expect(frames.at(-1)!.note).toBe('Sorted.')
  })

  it('does not change the input array', () => {
    const copy = [...input]
    sortFrames('quick', copy)
    expect(copy).toEqual(input)
  })

  it('handles empty and single-item lists', () => {
    expect(sortFrames('bubble', []).at(-1)!.values).toEqual([])
    expect(sortFrames('insertion', [7]).at(-1)!.values).toEqual([7])
  })
})

describe('binarySearchFrames', () => {
  const list = [1, 3, 5, 7, 9, 11]

  it('finds a present value', () => {
    expect(binarySearchFrames(list, 7).at(-1)!.found).toBe(3)
  })

  it('reports a missing value', () => {
    const last = binarySearchFrames(list, 4).at(-1)!
    expect(last.found).toBeNull()
    expect(last.note).toContain('not in the list')
  })
})

describe('graph algorithms', () => {
  it('BFS and DFS visit every node of the connected sample graph exactly once', () => {
    for (const frames of [bfsFrames(sampleGraph, 0), dfsFrames(sampleGraph, 0)]) {
      const visited = frames.at(-1)!.visited
      expect([...visited].sort()).toEqual(sampleGraph.nodes.map((_, i) => i))
    }
  })

  it('Dijkstra gives the known shortest distances from A', () => {
    // A-C 2, C-B 1 -> B 3, B-D 5 -> D 8, D-E 2 -> E 10, D-F 6 -> F 14, E-G 3 -> G 13, G-F 1 -> F 14, G-H 2 -> H 15
    const dist = dijkstraFrames(sampleGraph, 0).at(-1)!.dist!
    expect(dist).toEqual([0, 3, 2, 8, 10, 14, 13, 15])
  })
})
