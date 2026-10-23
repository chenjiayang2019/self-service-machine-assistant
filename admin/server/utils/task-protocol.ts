/**
 * 任务上报协议的**唯一翻译点**。
 *
 * 背景：三类任务的成功阶段各不相同，历史上散落在三个 store 里各写一份条件：
 *   升级 = verify / install
 *   前端 = install / command
 *   系统 = verify
 * 猜错 stage 的后果是"任务永远不收敛"——不报错、页面一直显示进行中（一天内三次踩中）。
 *
 * 现在把这张表固定在**一处**：新增任务类型只改 SUCCESS_STAGES，收敛逻辑不用动。
 * 本文件保持纯函数（不碰数据库），便于单测。
 */

export type TaskPhase = 'queued' | 'running' | 'done'
export type TaskOutcome = 'success' | 'fail'

/** 各任务类型视为"执行成功（终态）"的 stage 集合 —— 只在这里维护 */
export const SUCCESS_STAGES: Record<string, readonly string[]> = {
  upgrade: ['verify', 'install'],
  nginx: ['install', 'command'],
  // screenshot：远程截屏，上传成功即终态（无重启后的 verify 环节）
  system: ['verify', 'screenshot']
}

/** 上报阶段的归一化映射（终端上报的原始 stage → 语义阶段） */
export const STAGE_ALIASES: Record<string, string> = {
  check: 'running',
  download: 'running',
  install: 'install',
  command: 'command',
  verify: 'verify',
  rollback: 'fail'
}

export interface NormalizedReport {
  /** running=执行中；done=已到终态 */
  phase: TaskPhase
  /** 仅 phase=done 时有意义；执行中为 null */
  outcome: TaskOutcome | null
  /** 归一化后的 stage（rollback 等直接映射为 fail） */
  stage: string
}

/**
 * 把「类型 + stage + result」翻译成统一的 phase/outcome。
 * 规则：result=fail ⇒ 终态失败；stage ∈ 该类型的成功集合 且 result=success ⇒ 终态成功；其余 ⇒ 执行中。
 */
export function normalizeReport(kind: string, stage: string, result: string): NormalizedReport {
  const normalizedKind = String(kind ?? '').toLowerCase().trim()
  const rawStage = String(stage ?? '').toLowerCase().trim()
  const rawResult = String(result ?? '').toLowerCase().trim()
  const normalized = STAGE_ALIASES[rawStage] ?? rawStage

  if (rawResult === 'fail' || normalized === 'fail') {
    return { phase: 'done', outcome: 'fail', stage: normalized }
  }

  const successStages = SUCCESS_STAGES[normalizedKind] ?? []
  if (rawResult === 'success' && successStages.includes(normalized)) {
    return { phase: 'done', outcome: 'success', stage: normalized }
  }

  return { phase: 'running', outcome: null, stage: normalized }
}

/** 便捷判定：这条上报是否代表"该终端已完成该任务" */
export function isTaskCompleted(kind: string, stage: string, result: string): boolean {
  const n = normalizeReport(kind, stage, result)
  return n.phase === 'done' && n.outcome === 'success'
}
