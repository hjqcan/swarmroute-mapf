# SwarmRoute MAPF — 多機路徑規劃系統

> A multi-robot (AGV) **lifelong path-planning & traffic-control** engine, built as a Domain-Driven set of
> bounded contexts on **.NET 10 / C# 14**, with an in-memory closed-loop simulator and a web visualizer.
> Robots travel from A to B across a shared roadmap **without ever colliding** — the whole system exists to
> make that guarantee, and to let you watch it happen.

SwarmRoute is a clean-architecture re-platforming of an early MAPF prototype (`third-party/AJR.MAPF`) onto the
DDD conventions of a reference codebase (`third-party/grukirbs`). The fleet-control problem is decomposed into
**four domains** the industry treats as separate concerns, plus an orchestration loop and an observable
simulation:

| 領域 / Context | What it owns | README |
|---|---|---|
| **Map — 資源 / 地圖** | The static roadmap: control points (CP), directed lanes, mutual-exclusion blocks; the in-memory `RoadmapGraph` read model. | [Map/README.md](Map/README.md) |
| **Path Planning — 路徑規劃** | Single-agent route search over the graph; lifts a route into a space-time path. | [PathPlanning/README.md](PathPlanning/README.md) |
| **Traffic Control — 交通管制** | Right-of-way: interval-based space-time reservations (who may occupy which resource, when); grant / deny / release. | [TrafficControl/README.md](TrafficControl/README.md) |
| **Liveness — 活性** | Keeps the fleet making progress, two decision-only ways: **prevents** wait-for cycles at reservation grant time (the RAG check TrafficControl consults), and owns the synchronous `ILivenessPolicy` that resolves **physical** standoffs (head-on yield, PIBT, CBS, parked step-aside) the reservation table cannot see. | [Liveness/README.md](Liveness/README.md) |
| **Coordination — 協調** | The RHCR rolling-horizon control loop that orchestrates the four domains into one fleet tick. | [Coordination/README.md](Coordination/README.md) |
| **Simulation — 模擬** | DB-free closed-loop **executor + verifier** and the HTTP replay API that drives the whole stack. | [Simulation/README.md](Simulation/README.md) |
| **SwarmRoute Web — 前端** | React/Vite "dispatcher's console" that runs scenarios and replays them on a canvas. | [host/swarmroute-web/README.md](host/swarmroute-web/README.md) |

Design background and the team plan live in [`docs/architecture-design.md`](docs/architecture-design.md) and
[`docs/team-implementation-plan.md`](docs/team-implementation-plan.md).

---

## Architecture

Clean architecture, one-way dependencies. Each context is a vertical slice
(`Domain.Shared → Domain → Application.Contract → Application → Infra.Data → Infra.CrossCutting.IoC → Api`)
and contexts talk **only** through `Application.Contract` interfaces and the shared **Kernel** — never across
each other's domain internals.

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ swarmroute-web   React 19 / Vite — dispatcher's console, HTML5-canvas replay   │
└─────────────────────────────────┬──────────────────────────────────────────────┘
                                   │  POST /api/simulation/run   (Vite dev-proxy)
┌─────────────────────────────────▼──────────────────────────────────────────────┐
│ Host   ASP.NET Core — composition root, SimulationController, integration       │
│        adapters (Map-backed topology, in-memory simulation engine)              │
└─────────────────────────────────┬──────────────────────────────────────────────┘
┌─────────────────────────────────▼──────────────────────────────────────────────┐
│ Simulation 模擬   FleetLoopDriver (tick executor + right-of-way gate),           │
│                   ManualFleetClock, per-request in-memory engine, replay DTO    │
└─────────────────────────────────┬──────────────────────────────────────────────┘
                                   │  RunCycleAsync / ReleaseAsync
┌─────────────────────────────────▼──────────────────────────────────────────────┐
│ Coordination 協調   RHCR rolling-horizon cycle — orchestrates the four domains   │
└────┬──────────────────────┬───────────────────────┬─────────────────────────────┘
     │ IRoadmapQueryService  │ IPathPlanner           │ ITrafficCoordinatorAppService
     │                       │ IReservationQuery      │           │  IWouldCloseCycleDetector
┌────▼─────────┐   ┌─────────▼────────┐   ┌───────────▼──────┐    │   ┌───────────────┐
│ Map 資源/地圖 │   │ PathPlanning      │   │ TrafficControl   │◄───┼───│ Liveness 活性  │
│ RoadmapGraph │   │ Dijkstra / SIPP │   │ 交通管制 (預約表) │ grant-time│ RagCycleDetector│
└──────────────┘   └──────────────────┘   └──────────────────┘  veto  └───────────────┘
       └───────────────────────┴───────────────────────┴────────────────┬───────────┘
┌─────────────────────────────────────────────────────────────────────────▼──────────┐
│ Shared / Kernel   SpatioTemporal.Kernel (ResourceRef, SpaceTimePath, TimeInterval,   │
│   IFleetClock, IReservationView, SafeInterval), EventBus, Domain.Abstractions,       │
│   Infra.Data.Core, StateMachine.Core, vendored graph algorithms, NetDevPack          │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

Key seams (the only ways contexts couple):

- **`IRoadmapQueryService`** (Map) → the `RoadmapGraph` read model consumed by PathPlanning, Coordination, Simulation.
- **`IPathPlanner`** (PathPlanning) → single-agent planning, called by Coordination.
- **`IReservationQuery`** — *declared* by PathPlanning (`NullReservationQuery` default), *implemented* by TrafficControl (`ReservationService`), which overrides the registration at composition time.
- **`ITrafficCoordinatorAppService`** (TrafficControl) → `TryReserve` / `Release` / `BlockedResources`, the write seam Coordination drives.
- **`IWouldCloseCycleDetector`** — *declared* by TrafficControl, *implemented* by Liveness's `RagCycleDetector`. Consulted **inside** `ReservationTable.TryGrant` (only when the request's `PreventDeadlockCycles` flag is on) to refuse a grant that would close a wait-for cycle — grant-time prevention, not a reactive event.
- **`ILivenessPolicy`** (Liveness) → the synchronous physical-standoff policy the Simulation executor (`FleetLoopDriver`) consults once per phase per tick to resolve head-on swaps / blocking chains / parked-sealed goals.
- **`IFleetClock`** (Kernel) → the time axis every reservation interval is expressed against.

---

## How the closed loop works

**One coordination cycle** (`CoordinationCycleService.RunCycleAsync`, the RHCR rolling horizon) — agents are
processed in a deterministic priority order; each one plans, tries to take right-of-way, and on denial prunes
the contended resources and re-plans within a bounded budget:

```
for each agent goal (ascending Priority, then ordinal id):
   graph  = Map.GetGraph(roadmap)
   view   = TrafficControl.ReservationView
   path   = PathPlanning.Plan(graph, request, view)        # Dijkstra or SIPP, selected by PlannerKind
   outcome= TrafficControl.TryReserve(path, agent)          # whole-path interval lock
   if Queued/Blocked:  prune the blocking CP/Lane → re-plan (bounded)   # = "wait / detour"
```

**The executor** (`FleetLoopDriver`, in the Simulation context) turns cycles into motion, one tick at a time,
and is the component that makes the run **observable and collision-free**:

```
tick 0 : record initial frame (every AGV waiting at its start)
each tick t:
   clock ← t                          # tick-driven ManualFleetClock (see below)
   plan + reserve idle agents          # via RunCycleAsync, parked vehicles passed as obstacles
   for each en-route agent (priority order):
       next = the agent's next CP
       if next is occupied this tick → WAIT   (right-of-way gate)
            └ if the blocker is a *parked* (arrived) vehicle → DROP reservation & re-route
       else → advance one CP, release the CP+lane behind
       on arrival → release all leases, mark the goal cell a parked obstacle
   record a frame
```

### The collision-freedom guarantee

Two independent layers, so a same-cell collision is impossible *by construction*:

1. **Reservation layer** — TrafficControl coordinates *who plans through which control point, and when*, via
   interval-exclusive leases.
2. **Executor right-of-way gate** — a vehicle never enters a control point another vehicle occupies this tick;
   it waits, or re-routes around a parked vehicle.

A genuine standoff therefore degrades to an honest **`DidNotConverge`** status — never a crash, never a
collision.

> **Why a tick clock matters.** Production's `SystemFleetClock` reports wall-clock milliseconds. Because cycles
> run sub-millisecond, two reservations the table considered time-separated could land on the same control
> point on the same *tick* — the reservation time axis and the execution axis were uncorrelated. The simulation
> injects a **`ManualFleetClock`** (one tick = one CP hop), putting reservations and execution on one axis and
> making the interval guarantee real and the run reproducible. This is the keystone of the closed loop — see
> [Simulation/README.md](Simulation/README.md).

---

## Tech stack

- **.NET 10.0 / C# 14**, EF Core 10, Npgsql/PostgreSQL (snapshot/audit only — the hot path is in-memory),
  CAP + Hangfire (integration events / jobs), AutoMapper, **NetDevPack** base classes (`Entity`,
  `IAggregateRoot`, `ValueObject`, `DomainEvent`, `IUnitOfWork`), vendored graph algorithms.
- **Frontend:** React 19 + TypeScript (strict) + Vite 7 + Tailwind 3 + Ant Design 6 (themed) + Zustand 5 +
  react-intl (zh-CN / en) + raw HTML5 Canvas.

## Repository layout

```
Map/  PathPlanning/  TrafficControl/  Liveness/   # the four domains (each: per-context README + DDD layers)
Coordination/                                     # RHCR orchestration loop
Simulation/                                       # closed-loop executor + in-memory engine + replay DTOs
Shared/                                           # Kernel, EventBus, Domain.Abstractions, Infra.Data.Core, StateMachine.Core
host/SwarmRoute.Host/                             # ASP.NET Core composition root + Simulation HTTP API + adapters
host/swarmroute-web/                              # React/Vite simulator & visualizer
tests/                                            # SwarmRoute.Integration.Tests (closed-loop + cycle integration)
docs/                                             # architecture design + team plan
src/vendor/                                       # vendored graph data-structures/algorithms
third-party/                                      # reference material: AJR.MAPF (prototype) + grukirbs (DDD reference)
lib/                                              # NetDevPack
SwarmRoute.Mapf.sln
```

Each domain also has unit tests (`SwarmRoute.<Context>.Tests`); the cross-context behaviour is covered by
`tests/SwarmRoute.Integration.Tests`.

---

## Getting started

### Prerequisites
- .NET 10 SDK
- Node.js + npm (for the frontend)
- **No database required** — the simulation API and the integration tests run entirely in-memory. (PostgreSQL
  is only needed for the EF-backed Map import/snapshot paths, which the simulator does not touch.)

### Build & test
```bash
dotnet build                       # whole solution
dotnet test                        # full suite (Map, PathPlanning, TrafficControl, Liveness, Integration)
```

### Run the backend (no DB)
```bash
ASPNETCORE_URLS=http://localhost:5062 dotnet run --project host/SwarmRoute.Host
```

Drive a simulation directly:
```bash
curl -s -XPOST localhost:5062/api/simulation/run \
  -H 'content-type: application/json' \
  -d '{"width":16,"height":16,"agvCount":12,"planner":"Sipp"}'
# → { field, agents, timeline{frames[{tick, positions[…]}]}, stats{status, collisions, arrived, replans, …} }
```
`stats.status` is `Completed` | `CollisionDetected` | `DidNotConverge`. (`CollisionDetected` is a regression
indicator — the engine is collision-free by construction; dense, infeasible packings report `DidNotConverge`.)

### Run the web simulator
```bash
cd host/swarmroute-web
npm install
npm run dev            # http://localhost:5173  (Vite proxies /api → http://localhost:5062, no CORS)
```
Set a field size + AGV count, press **运行 (Run)**, and watch each AGV travel A→B along its planned path while
the **space-time reservation ribbon** shows why no two ever share a control point.

### Run MovingAI MAPF benchmarks
The simulation accepts the [MovingAI MAPF benchmark](https://movingai.com/benchmarks/mapf/index.html) files as
text. `movingAiMap` (a `.map` file) replaces the grid size and the layout preset. `movingAiScenario` (the map's
`.scen` file) fixes each AGV's start and goal, so AGV `i` runs the file's `i`-th task.
```bash
jq -n --rawfile map random-32-32-20.map --rawfile scen random-32-32-20-random-1.scen \
  '{width:1,height:1,agvCount:20,planner:"Sipp",movingAiMap:$map,movingAiScenario:$scen}' |
  curl -s -XPOST localhost:5062/api/simulation/run -H 'content-type: application/json' -d @-
```
`POST /api/simulation/benchmark` compares solver setups in one request. Every configuration runs every `.scen`
file at every fleet size, and each row reports the solved count, success rate, mean flowtime, mean makespan
and mean runtime:
```bash
jq -n --rawfile map random-32-32-20.map --rawfile scen random-32-32-20-random-1.scen \
  '{movingAiMap:$map, scenarios:[{name:"random-1",text:$scen}], fleetSizes:[10,20,30],
    configurations:[{name:"sipp",planner:"Sipp"},
                    {name:"sipp+pibt",planner:"Sipp",jointResolver:"Pibt",stepAside:true,preventDeadlockCycles:true}]}' |
  curl -s -XPOST localhost:5062/api/simulation/benchmark -H 'content-type: application/json' -d @-
```
In the web console, the simulator's **Import MovingAI .map** / **.scen** buttons load the same files for a
single run, and the **Benchmark** view runs the comparison and shows the table.

### Run with Docker Compose (PostgreSQL + RabbitMQ)
```bash
docker compose up --build      # postgres:16 + rabbitmq:3-management + the host on :8080
curl -s -XPOST localhost:8080/api/simulation/run -H 'content-type: application/json' \
     -d '{"width":16,"height":16,"agvCount":12}'
curl -s localhost:8080/health  # liveness
```
PostgreSQL backs the Map + TrafficControl EF paths (topology + reservation snapshots); RabbitMQ is the broker
the CAP integration-event transport binds to (`EventBus:UseInMemory=false`). The closed-loop/simulation path
itself is in-memory, so the host is usable with or without the broker. Architecture decisions are recorded in
[`docs/adr/`](docs/adr/).

---

## Status & roadmap

**v0 (closed).** End-to-end closed loop, fully green, collision-free by construction:
- Dijkstra shortest-path planning + blacklist-driven prune-and-replan.
- Whole-path, interval-based reservations (SIPP-ready model).
- Liveness: opt-in grant-time wait-for-cycle prevention (`RagCycleDetector` over the resource-allocation graph) plus the synchronous physical-standoff policy the executor consults.
- Tick-synchronous executor with a right-of-way gate and parked-vehicle rerouting.
- In-memory simulation API + canvas replay frontend.

Verified across a density sweep (10×10, 16×16, 20×20 grids; up to dozens of AGVs; many seeds): **zero
collisions everywhere**; typical densities complete; only genuinely over-packed fields report `DidNotConverge`.

**v1 (closed).** SIPP is implemented behind the unchanged `IPathPlanner` seam and is exercised through the
real Coordination + PathPlanning + TrafficControl + Simulation engine:
- `PlannerKind.Sipp` selects `SippPathPlanner`, which searches `IReservationView.FreeIntervals` / `IsFree`
  and inserts waits by lengthening CP dwell intervals.
- The simulation engine accepts `"planner":"Sipp"` and switches `FleetLoopDriver` to schedule-faithful
  execution on the same `ManualFleetClock` tick axis.
- The web console exposes a SIPP / Dijkstra selector and defaults the simulation form to SIPP.
- The host's autonomous background loop still defaults to `Planning:DefaultPlanner = Dijkstra` unless the
  deployment config flips it to `Sipp`; the simulation/API path is per-request selectable.

Verification evidence: `dotnet test SwarmRoute.Mapf.sln` passes, including `SippPathPlannerTests` and
`SippClosedLoopTests`; `POST /api/simulation/run` with a 7×7 / 16-AGV SIPP run returns `Completed`, `0`
collisions, and all agents arrived.

**Next.** v2 is priority SIPP + rolling horizon / prevention, and v3 is local CBS/CCBS plus continuous-time
SIPPwRT.

---

## Provenance

- `third-party/AJR.MAPF` — the original MAPF prototype (the real logic lived in `AJR.Platform.Minimal`); its
  CBS "couldn't lock the path → wait / replan" behaviour is re-expressed here as the Coordination
  prune-and-replan loop, and its `GraphMap` lock/unlock as TrafficControl's interval leases.
- `third-party/grukirbs` — the DDD / clean-architecture reference whose layering and NetDevPack conventions
  this codebase mirrors.
