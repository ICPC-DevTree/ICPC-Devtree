import { BarController, BarElement, CategoryScale, Chart, LinearScale, Tooltip } from 'chart.js'
import { useEffect, useRef } from 'react'

Chart.register(BarController, BarElement, CategoryScale, LinearScale, Tooltip)

const BAR = '#22d3ee' // single series: the design's cyan accent on the dark surface
const MUTED = '#8a96b8'
const GRID = '#151d38'

export default function BarChart({ title, labels, values, unit, notes, horizontal = false, height = 240 }: {
  title: string; labels: string[]; values: number[]; unit: string; notes?: string[]; horizontal?: boolean; height?: number
}) {
  const canvas = useRef<HTMLCanvasElement>(null)

  useEffect(() => {
    const valueAxis = { beginAtZero: true, ticks: { precision: 0, color: MUTED }, grid: { color: GRID }, border: { display: false } }
    const categoryAxis = { ticks: { color: MUTED }, grid: { display: false } }
    const chart = new Chart(canvas.current!, {
      type: 'bar',
      data: { labels, datasets: [{ label: unit, data: values, backgroundColor: BAR, borderRadius: 4, maxBarThickness: 24 }] },
      options: {
        indexAxis: horizontal ? 'y' : 'x',
        maintainAspectRatio: false,
        animation: false,
        interaction: { mode: 'index', intersect: false, axis: horizontal ? 'y' : 'x' },
        scales: horizontal ? { x: valueAxis, y: categoryAxis } : { x: categoryAxis, y: valueAxis },
        plugins: { tooltip: { displayColors: false, callbacks: { afterLabel: (c) => notes?.[c.dataIndex] ?? '' } } },
      },
    })
    return () => chart.destroy()
  }, [labels, values, unit, notes, horizontal])

  return (
    <section className="card">
      <h2 className="mb-3 font-medium">{title}</h2>
      <div className="relative" style={{ height }}>
        <canvas ref={canvas} role="img" aria-label={title} />
      </div>
      <details className="mt-2 text-sm text-slate-400">
        <summary className="cursor-pointer">Show as table</summary>
        <table className="mt-2 w-full">
          <tbody>
            {labels.map((label, i) => (
              <tr key={label} className="border-t border-slate-800">
                <th scope="row" className="py-1 text-left font-normal">{label}</th>
                <td className="text-right tabular-nums">{values[i]} {unit.toLowerCase()}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </details>
    </section>
  )
}
