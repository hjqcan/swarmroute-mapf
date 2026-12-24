import { useRef, useState } from 'react'
import { Alert, Button, Checkbox, Input, Table } from 'antd'
import { FileUp, Loader2, Play } from 'lucide-react'
import { useIntl } from 'react-intl'
import AppHeader from '@/components/AppHeader'
import { runBenchmark } from '@/api/simulation'
import { HttpError } from '@/api/client'
import type { BenchmarkConfiguration, BenchmarkRow, BenchmarkScenarioFile } from '@/types'

/** The solver setups offered for comparison; the joint resolvers run with step-aside and deadlock prevention on. */
const CONFIGURATIONS: BenchmarkConfiguration[] = [
  { name: 'Dijkstra', planner: 'Dijkstra' },
  { name: 'SIPP', planner: 'Sipp' },
  { name: 'SIPP + PIBT', planner: 'Sipp', jointResolver: 'Pibt', stepAside: true, preventDeadlockCycles: true },
  { name: 'SIPP + CBS', planner: 'Sipp', jointResolver: 'Cbs', stepAside: true, preventDeadlockCycles: true },
]

const DEFAULT_FLEET_SIZES = '10, 20, 30'

/** Parses "10, 20, 30" into fleet sizes; null when any entry is not a positive integer or the list is empty. */
function parseFleetSizes(text: string): number[] | null {
  const entries = text.split(/[\s,，]+/).filter((entry) => entry !== '')
  const sizes = entries.map(Number)
  return sizes.length > 0 && sizes.every((size) => Number.isInteger(size) && size >= 1) ? sizes : null
}

function formatMean(value: number | null): string {
  return value == null ? '—' : value.toFixed(1)
}

/**
 * MovingAI benchmark comparison: pick a .map file, its .scen files, fleet sizes and solver setups, run them all
 * on the backend, and compare success rate, flowtime, makespan and runtime per setup and fleet size.
 */
export default function BenchmarkPage() {
  const intl = useIntl()
  const t = (id: string) => intl.formatMessage({ id })

  const mapInputRef = useRef<HTMLInputElement>(null)
  const scenarioInputRef = useRef<HTMLInputElement>(null)
  const [map, setMap] = useState<{ name: string; text: string } | null>(null)
  const [scenarios, setScenarios] = useState<BenchmarkScenarioFile[]>([])
  const [fleetSizesText, setFleetSizesText] = useState(DEFAULT_FLEET_SIZES)
  const [configurationNames, setConfigurationNames] = useState(CONFIGURATIONS.map((c) => c.name))
  const [rows, setRows] = useState<BenchmarkRow[]>([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const fleetSizes = parseFleetSizes(fleetSizesText)
  const canRun =
    map != null && scenarios.length > 0 && fleetSizes != null && configurationNames.length > 0 && !loading

  const importMap = async (file: File) => setMap({ name: file.name, text: await file.text() })
  const importScenarios = async (files: File[]) =>
    setScenarios(await Promise.all(files.map(async (file) => ({ name: file.name, text: await file.text() }))))

  const run = async () => {
    if (map == null || fleetSizes == null) return
    setLoading(true)
    setError(null)
    try {
      const result = await runBenchmark({
        movingAiMap: map.text,
        scenarios,
        fleetSizes,
        configurations: CONFIGURATIONS.filter((c) => configurationNames.includes(c.name)),
      })
      setRows(result.rows)
    } catch (err) {
      const detail = err instanceof HttpError ? err.detail : undefined
      setError(detail ?? (err as Error).message)
    } finally {
      setLoading(false)
    }
  }

  return (
    <div className="flex h-full min-h-0 flex-col bg-base text-text-primary">
      <AppHeader />

      <div className="flex min-h-0 flex-1 flex-col lg:flex-row">
        <aside className="flex shrink-0 flex-col gap-5 border-b border-hairline bg-panel p-4 lg:w-[280px] lg:border-b-0 lg:border-r">
          <div>
            <label className="mb-2 block text-xs font-medium text-text-muted">{t('benchmark.map')}</label>
            <input
              ref={mapInputRef}
              type="file"
              accept=".map"
              hidden
              onChange={(e) => {
                const file = e.target.files?.[0]
                if (file) void importMap(file)
                e.target.value = ''
              }}
            />
            <Button block icon={<FileUp size={16} />} onClick={() => mapInputRef.current?.click()}>
              <span className="truncate">{map?.name ?? t('controls.importMap')}</span>
            </Button>
          </div>

          <div>
            <label className="mb-2 block text-xs font-medium text-text-muted">{t('benchmark.scenarios')}</label>
            <input
              ref={scenarioInputRef}
              type="file"
              accept=".scen"
              multiple
              hidden
              onChange={(e) => {
                const files = Array.from(e.target.files ?? [])
                if (files.length > 0) void importScenarios(files)
                e.target.value = ''
              }}
            />
            <Button block icon={<FileUp size={16} />} onClick={() => scenarioInputRef.current?.click()}>
              <span className="truncate">
                {scenarios.length === 0
                  ? t('controls.importScenario')
                  : intl.formatMessage({ id: 'benchmark.scenarios.count' }, { count: scenarios.length })}
              </span>
            </Button>
          </div>

          <div>
            <label htmlFor="benchmark-fleet-sizes" className="mb-2 block text-xs font-medium text-text-muted">
              {t('benchmark.fleetSizes')}
            </label>
            <Input
              id="benchmark-fleet-sizes"
              value={fleetSizesText}
              status={fleetSizes == null ? 'error' : undefined}
              onChange={(e) => setFleetSizesText(e.target.value)}
            />
          </div>

          <div>
            <label className="mb-2 block text-xs font-medium text-text-muted">{t('benchmark.configurations')}</label>
            <Checkbox.Group
              className="flex flex-col gap-2"
              value={configurationNames}
              onChange={(names) => setConfigurationNames(names as string[])}
              options={CONFIGURATIONS.map((c) => c.name)}
            />
          </div>

          <Button
            type="primary"
            block
            disabled={!canRun}
            icon={loading ? <Loader2 size={16} className="animate-spin" /> : <Play size={16} />}
            onClick={() => void run()}
          >
            {t(loading ? 'controls.running' : 'controls.run')}
          </Button>
        </aside>

        <main className="flex min-h-0 min-w-0 flex-1 flex-col gap-3 overflow-y-auto p-4">
          {error != null && <Alert type="error" showIcon message={error} />}
          <Table<BenchmarkRow>
            size="small"
            pagination={false}
            dataSource={rows}
            rowKey={(row) => row.configuration + '/' + row.fleetSize}
            columns={[
              { title: t('benchmark.col.fleetSize'), dataIndex: 'fleetSize', sorter: (a, b) => a.fleetSize - b.fleetSize },
              { title: t('benchmark.col.configuration'), dataIndex: 'configuration' },
              {
                title: t('benchmark.col.solved'),
                render: (_, row) => row.solved + ' / ' + row.instances,
                sorter: (a, b) => a.successRate - b.successRate,
              },
              {
                title: t('benchmark.col.successRate'),
                render: (_, row) => (
                  <span className={row.successRate < 1 ? 'text-danger' : undefined}>
                    {(row.successRate * 100).toFixed(0)}%
                  </span>
                ),
              },
              { title: t('benchmark.col.flowtime'), render: (_, row) => formatMean(row.meanFlowtimeTicks) },
              { title: t('benchmark.col.makespan'), render: (_, row) => formatMean(row.meanMakespanTicks) },
              {
                title: t('benchmark.col.runtime'),
                render: (_, row) => row.meanRuntimeMs.toFixed(0),
                sorter: (a, b) => a.meanRuntimeMs - b.meanRuntimeMs,
              },
            ]}
          />
        </main>
      </div>
    </div>
  )
}
