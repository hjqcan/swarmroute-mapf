# FleetLearning · 用实际到站记录辅助长期派单

FleetLearning 预测一台空闲车接单后，多少个仿真 tick 能到达目标工位。Dispatch 在**同优先级、同截止期**的可达目标之间使用这个估计。原来的 SIPP 搜索、预约、通行检查和僵持处理继续负责执行。设计取舍见 [ADR-F6](../docs/adr/ADR-F6-fleet-learning.md)。

## 复跑一次完整实验

在仓库根目录使用 .NET 10 SDK 运行以下命令。无需数据库、模型服务或预先启动 Host。

```sh
dotnet run --file FleetLearning/compare.cs
```

[实验程序](compare.cs) 通过真实仿真引擎采集一次基线，在独立的临时目录保存并重载两个候选模型，然后对五组新订单分别运行原策略、影子模式和应用模式。遇到碰撞、记录截断、加载失败或影子轨迹与原策略不一致时退出并报错。临时模型随实验结束删除。

- 固定 36 × 3 的网格、3 台车、布局种子 7，每次仿真 540 tick、90 单。订单种子 1 用于采集，2 到 6 用于闭环对照。独立的 `lifelongTaskSeed` 改变释放抖动和优先级，原生成器仍按工位轮转。省略它会沿用旧的种子规则。
- `Priority` 执行原策略并采集。后缀 `-S` 仅预测，`-A` 允许改派。每行都是一次重新规划、重新执行的仿真。首次改派后，后续车辆状态与可选任务都可能变化。
- `opp / scored / back` 为可调整的决策数、整组预测成功数和回退数。`suggest / changed` 分别统计建议偏离基线和实际改派。`done / open` 为已完成和已释放未完成的任务数。`relP95 / asgP95` 是释放到首次到站、派单到首次到站的 P95，单位为 tick。`replans / crash` 是重规划次数和碰撞数。

### 本次小样本结果

训练截点为 tick 300。66 个到站样本用于拟合，2 个跨过截点，22 个留出。两种模型各覆盖 20 个留出样本，交集 19 个。交集上的平均绝对误差均为 0.74 tick，P95 绝对误差均为 8 tick。

| 订单种子 | 原策略完成单数 | 中位数模型完成单数 | 原策略释放至到站 P95 | 中位数模型释放至到站 P95 | 中位数模型实际改派 |
|---|---:|---:|---:|---:|---:|
| 2 | 89 | 90 | 200 | 226 | 1 |
| 3 | 90 | 90 | 223 | 223 | 0 |
| 4 | 90 | 90 | 141 | 141 | 0 |
| 5 | 90 | 90 | 218 | 218 | 0 |
| 6 | 89 | 89 | 189 | 189 | 0 |

五组基线共 229 次可调整决策。中位数模型在影子模式覆盖 118 次，提出 2 次不同建议。应用后车队状态发生变化，最终实际改派 1 次。回归模型覆盖 156 次，未改变选择。该组实验没有碰撞。没有证据表明模型可以稳定缩短长等待，默认保持关闭。

## 通过 Host 采集与训练

以下命令使用 Bash，在仓库根目录运行。第一个终端指定只由 Host 读取的模型文件路径。文件在采集阶段可以不存在。

```sh
export FleetLearning__ModelPath="$PWD/artifacts/fleet-learning/eta-model.json"
dotnet run --project host/SwarmRoute.Host --no-launch-profile -- --urls http://127.0.0.1:5187
```

第二个终端保存完整响应。训练器会检查运行状态、碰撞和记录完整性。新模型写入一个尚不存在的文件，已有文件会保留。

```sh
mkdir -p artifacts/fleet-learning
run_fleet_simulation() {
  curl -fsS http://127.0.0.1:5187/api/simulation/run \
    -H 'Content-Type: application/json' \
    -d "{\"width\":36,\"height\":3,\"agvCount\":3,\"seed\":7,\"scenarioMode\":\"LifelongDispatch\",\"lifelongHorizonTicks\":540,\"lifelongTaskSeed\":$1,\"fleetLearning\":\"$2\"}" \
    -o "artifacts/fleet-learning/$3"
}
run_fleet_simulation 1 Collect capture.json
dotnet run --project FleetLearning/SwarmRoute.FleetLearning.Worker -- artifacts/fleet-learning/capture.json 300 Median artifacts/fleet-learning/eta-model.json
run_fleet_simulation 2 Collect baseline.json
run_fleet_simulation 2 Shadow shadow.json
run_fleet_simulation 2 Apply applied.json
```

训练命令的四个参数依次为完整仿真响应、训练截止 tick、模型类型（`Median` 或 `Regression`）和输出路径。模型只会在之后的 Shadow 或 Apply 运行开始时读取一次。保留各版文件，切换路径时重启 Host，也可将经过检查的新文件原子替换到同一路径。请求无法传入文件路径。SHA-256 用于核对模型内容与版本，部署方仍需确保文件来源可信。

| 请求中的 `fleetLearning` | 读取模型 | 实际选择 | 响应 |
|---|---|---|---|
| `Off` 或省略 | 否 | 原策略 | 省略学习字段 |
| `Collect` | 否 | 原策略 | 候选快照、实际派单与执行结果 |
| `Shadow` | 是 | 原策略 | 加入预测、建议、分歧与回退原因 |
| `Apply` | 是 | 可采纳建议 | 同时记录原选择、建议和实际选择 |

仅对 `LifelongDispatch` 且正数 `lifelongHorizonTicks` 生效。原有固定工位演示仍优先。请求可以设置非负的 `etaMinimumImprovementTicks`，预估改善低于该阈值则保留基线。缺模型、作用域不符、批次不完整、预测异常或超出覆盖范围均整批回退。运行层的问题见 `fleetLearning.modelIssue`，单次决策的原因见 `observations[].decision.fallbackReason`。

## 数据流与限制

1. **派单时**，按每辆车当前决策时刻采集所有已释放候选。距离是地图权重。队长是去该工位的待派任务数，含当前候选。已承诺来车只统计已派单且尚未到站的车辆，同一 tick 较早分配的车也计入。仅在可比组含至少两个可达目标时批量评分。ETA 相同则按距离和任务 ID 的 ordinal 顺序决胜。
2. **执行时**，每个任务在一次运行中只派发一次。决策序号和任务 ID 在本次运行内唯一。首次进入目标工位的 InService 分支记录 `dockTick`，清场后回到停车位才记录 `completedTick`。未到站的记录保留空标签并计入 `censored`。两个到站 P95 只涵盖已到站任务。原有 `lifelong.p95WaitTicks` 仍统计完工任务的释放至派单耗时。
3. **离线训练时**，只用实际派发任务的特征和到站标签。截止时刻及之前已到站的样本用于训练，之后才派单的有标签任务用于验证。跨界、截尾和未选候选均排除。至少需要 4 个训练样本和 1 个留出样本。中位数模型优先使用至少 3 条记录的起终点组合，稀疏时按相同距离取中位数。回归模型以距离、队长和已承诺来车拟合带 L2 正则的线性回归，拒绝超出训练范围的特征。两个模型使用相同的验证交集比较误差。
4. **回退时**，下一次请求指定 Off 即可。当前作用域限定离散仿真、场地、地图布局摘要、特征版本和 tick 单位。学习结果不会改变已经授予的路权。评分是同步的本地查表或线性计算，没有外部调用或硬实时期限保证。
5. **容量与来源**，每次运行最多保留 100,000 条候选明细。超过预算时整条决策不留存，继续派单并增加 `droppedDecisions`，依赖完整样本的汇总返回 null，训练器拒绝截断数据。Host 仅在响应中返回记录。生产接入还需要控制器到站回执、持久化日志、重派与取消处理、现场回放和发布审批。当前没有向实车派发任何学习指令。
