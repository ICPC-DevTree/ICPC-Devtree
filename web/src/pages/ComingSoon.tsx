import type { Module } from '../modules'

export default function ComingSoon({ module }: { module: Module }) {
  return (
    <>
      <h1 className="text-2xl font-semibold">{module.name}</h1>
      <p className="mt-2 text-slate-400">{module.summary}</p>
      <p className="mt-6 rounded-lg border border-dashed border-slate-700 p-6 text-sm text-slate-400">
        Not built yet. It arrives in Part {module.part}.
      </p>
    </>
  )
}
