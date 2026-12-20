// Helpers for problem statements fetched as HTML (Codeforces, Kattis).
export type Sample = { input: string; output: string }

function preText(pre: Element): string {
  const lines = pre.querySelectorAll('.test-example-line')
  if (lines.length > 0) return Array.from(lines).map((l) => l.textContent ?? '').join('\n').trim()
  // Codeforces keeps line breaks as <br>; textContent drops them.
  const clone = pre.cloneNode(true) as Element
  clone.querySelectorAll('br').forEach((br) => br.replaceWith('\n'))
  return (clone.textContent ?? '').replace(/\r/g, '').trim()
}

// Reads the sample tests out of statement HTML (Codeforces .sample-test blocks and Kattis table.sample rows).
export function extractSamples(html: string): Sample[] {
  const doc = new DOMParser().parseFromString(html, 'text/html')
  const samples: Sample[] = []
  doc.querySelectorAll('.sample-test').forEach((block) => {
    const inputs = block.querySelectorAll('.input pre')
    const outputs = block.querySelectorAll('.output pre')
    inputs.forEach((pre, i) => { if (outputs[i]) samples.push({ input: preText(pre), output: preText(outputs[i]) }) })
  })
  if (samples.length === 0) {
    doc.querySelectorAll('table.sample tr').forEach((row) => {
      const pres = row.querySelectorAll('pre')
      if (pres.length >= 2) samples.push({ input: preText(pres[0]), output: preText(pres[1]) })
    })
  }
  return samples
}

// Compares program output with the expected one the way judges do: trailing spaces and blank lines do not matter.
export function sameOutput(a: string, b: string): boolean {
  const norm = (s: string) => s.replace(/\r/g, '').split('\n').map((l) => l.trimEnd()).join('\n').trim()
  return norm(a) === norm(b)
}
