// Emailed links keep their secret after '#', which a browser never sends to any server, proxy or log.
// Links sent before that change used '?', so both forms are read ('#' first).
export function readLinkParams(hash: string, search: string): { get: (key: string) => string | null } {
  const fromHash = new URLSearchParams(hash.replace(/^#/, ''))
  const fromQuery = new URLSearchParams(search)
  return { get: (key) => fromHash.get(key) ?? fromQuery.get(key) }
}
