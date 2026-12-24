import { post } from './client'
import type { BenchmarkRequest, BenchmarkResult, SimulationRequest, SimulationResult } from '@/types'

// A benchmark runs every instance synchronously on the backend; unsolved instances run to the tick limit.
const BENCHMARK_TIMEOUT_MS = 30 * 60_000

/**
 * Run a multi-AGV simulation on the backend engine and return the full result
 * (field + per-agent plans + tick-by-tick timeline + stats).
 *
 * The endpoint returns the DTO directly as camelCase JSON, so `post` already
 * yields the typed `SimulationResult` — no { code, msg, data } unwrap.
 */
export function runSimulation(req: SimulationRequest): Promise<SimulationResult> {
  return post<SimulationResult>('/simulation/run', req)
}

/**
 * Run MovingAI benchmark instances in batch: every configuration on every .scen file at every fleet size.
 * Returns one aggregate row per configuration and fleet size.
 */
export function runBenchmark(req: BenchmarkRequest): Promise<BenchmarkResult> {
  return post<BenchmarkResult>('/simulation/benchmark', req, { timeoutMs: BENCHMARK_TIMEOUT_MS })
}
