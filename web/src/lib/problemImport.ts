export type ProblemDraft = {
  platform: string; externalId: string; url: string; title: string
  statement: string; inputDescription: string; outputDescription: string; constraints: string
  samples: { input: string; output: string }[]
  timeLimitMs: number | null; memoryLimitMb: number | null
  rating: number | null; tags: string[]; missing: string[]
}

export const MAX_STATEMENT = 20000

// The contest page shows one Markdown statement, so the separate imported parts are joined into it.
export function composeStatement(d: { statement: string; inputDescription: string; outputDescription: string; constraints: string; url?: string; platform?: string }): string {
  const parts = [d.statement.trim()]
  if (d.inputDescription.trim()) parts.push(`## Input\n\n${d.inputDescription.trim()}`)
  if (d.outputDescription.trim()) parts.push(`## Output\n\n${d.outputDescription.trim()}`)
  if (d.constraints.trim()) parts.push(`## Constraints\n\n${d.constraints.trim()}`)
  if (d.url && d.platform) parts.push(`*Original problem on ${d.platform}: ${d.url}*`)
  return parts.filter(Boolean).join('\n\n')
}
