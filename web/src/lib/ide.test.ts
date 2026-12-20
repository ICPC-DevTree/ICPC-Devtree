import { describe, expect, it } from 'vitest'
import { bracketProblems } from '../components/CodeIde'
import { deriveState, formatDuration } from '../pages/Arena'
import { parseMarks } from './ideData'
import { extractSamples, sameOutput } from './statement'

describe('statement samples', () => {
  it('reads Codeforces sample blocks, including line-by-line pre content', () => {
    const html = `<div class="sample-test"><div class="input"><div class="title">Input</div><pre><div class="test-example-line">3</div><div class="test-example-line">1 2 3</div></pre></div>
      <div class="output"><div class="title">Output</div><pre>6<br>7</pre></div></div>`
    expect(extractSamples(html)).toEqual([{ input: '3\n1 2 3', output: '6\n7' }])
  })
  it('reads Kattis sample tables', () => {
    const html = '<table class="sample"><tr><th>Sample Input 1</th><th>Sample Output 1</th></tr><tr><td><pre>1 2\n</pre></td><td><pre>3\n</pre></td></tr></table>'
    expect(extractSamples(html)).toEqual([{ input: '1 2', output: '3' }])
  })
  it('compares outputs like a judge', () => {
    expect(sameOutput('1 2  \n3\n\n', '1 2\n3')).toBe(true)
    expect(sameOutput('1 2', '1 3')).toBe(false)
  })
})

describe('editor helpers', () => {
  it('finds unmatched brackets but ignores strings and comments', () => {
    expect(bracketProblems('cpp', 'int main() { return 0; }')).toEqual([])
    expect(bracketProblems('cpp', 'int main() { // )\n  char c = \'(\'; string s = "{";\n}')).toEqual([])
    expect(bracketProblems('cpp', 'int main() { f(1; }').map((p) => p.message)).toContain("Unclosed '('")
    expect(bracketProblems('python', 'print("a(" # )\n').map((p) => p.message)).toEqual(["Unclosed '('"])
    expect(bracketProblems('python', 'x = (1 + 2))').map((p) => p.message)).toEqual(["Unmatched ')'"])
  })
  it('turns compiler output into line marks', () => {
    expect(parseMarks('cpp', "main.cpp:5:3: error: 'x' was not declared in this scope")).toEqual([{ line: 5, col: 3, message: "'x' was not declared in this scope", severity: 'error' }])
    expect(parseMarks('java', 'Main.java:7: error: cannot find symbol')[0].line).toBe(7)
    expect(parseMarks('python', '  File "script.py", line 4\n    x = \nSyntaxError')[0].line).toBe(4)
  })
})

describe('contest clock', () => {
  const c = { startsAt: '2026-01-01T10:00:00Z', endsAt: '2026-01-01T15:00:00Z', freezesAt: '2026-01-01T14:00:00Z' }
  it('changes state exactly at the boundaries', () => {
    expect(deriveState(c, Date.parse('2026-01-01T09:59:59Z'))).toBe('upcoming')
    expect(deriveState(c, Date.parse('2026-01-01T10:00:00Z'))).toBe('running')
    expect(deriveState(c, Date.parse('2026-01-01T14:00:00Z'))).toBe('frozen')
    expect(deriveState(c, Date.parse('2026-01-01T15:00:00Z'))).toBe('ended')
  })
  it('formats durations', () => {
    expect(formatDuration(3_725_000)).toBe('01:02:05')
    expect(formatDuration(90_000_000)).toBe('1d 01:00:00')
    expect(formatDuration(-5)).toBe('00:00:00')
  })
})
