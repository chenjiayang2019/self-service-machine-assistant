/**
 * 任务上报协议的回归测试（无需额外依赖）：
 *   node --experimental-strip-types admin/scripts/test-task-protocol.mjs
 *
 * 覆盖三类任务的"成功阶段"差异 —— 这是历史上反复踩的坑：
 * 猜错 stage ⇒ 任务永不收敛，而且不报错。
 */
import assert from 'node:assert/strict'
import { normalizeReport, isTaskCompleted, SUCCESS_STAGES } from '../server/utils/task-protocol.ts'

let passed = 0
function check(name, fn) {
  try { fn(); passed++; console.log('  ✓ ' + name) }
  catch (e) { console.error('  ✗ ' + name + '\n    ' + e.message); process.exitCode = 1 }
}

console.log('=== 各类型成功阶段 ===')
check('upgrade: verify + success ⇒ 完成', () => assert.equal(isTaskCompleted('upgrade', 'verify', 'success'), true))
check('upgrade: install + success ⇒ 完成', () => assert.equal(isTaskCompleted('upgrade', 'install', 'success'), true))
check('upgrade: download + success ⇒ 未完成', () => assert.equal(isTaskCompleted('upgrade', 'download', 'success'), false))

check('nginx: install + success ⇒ 完成', () => assert.equal(isTaskCompleted('nginx', 'install', 'success'), true))
check('nginx: command + success ⇒ 完成', () => assert.equal(isTaskCompleted('nginx', 'command', 'success'), true))
check('nginx: verify + success ⇒ 未完成（不是它的成功阶段）', () => assert.equal(isTaskCompleted('nginx', 'verify', 'success'), false))

check('system: verify + success ⇒ 完成', () => assert.equal(isTaskCompleted('system', 'verify', 'success'), true))
check('system: screenshot + success ⇒ 完成（远程截屏上传即终态）', () => assert.equal(isTaskCompleted('system', 'screenshot', 'success'), true))
check('system: install + success ⇒ 未完成', () => assert.equal(isTaskCompleted('system', 'install', 'success'), false))
check('system: command + success ⇒ 未完成', () => assert.equal(isTaskCompleted('system', 'command', 'success'), false))

console.log('=== 失败与进行中 ===')
check('任何类型 result=fail ⇒ 终态失败', () => {
  for (const kind of ['upgrade', 'nginx', 'system']) {
    const n = normalizeReport(kind, 'install', 'fail')
    assert.equal(n.phase, 'done')
    assert.equal(n.outcome, 'fail')
  }
})
check('rollback ⇒ 终态失败', () => {
  const n = normalizeReport('upgrade', 'rollback', 'success')
  assert.equal(n.outcome, 'fail')
})
check('执行中上报 ⇒ phase=running、outcome=null', () => {
  const n = normalizeReport('system', 'command', 'pending')
  assert.equal(n.phase, 'running')
  assert.equal(n.outcome, null)
})
check('未知类型不会抛异常，按执行中处理', () => {
  const n = normalizeReport('unknown-kind', 'verify', 'success')
  assert.equal(n.phase, 'running')
})
check('大小写不敏感', () => {
  assert.equal(isTaskCompleted('SYSTEM', 'VERIFY', 'SUCCESS'), true)
})

console.log('=== 成功阶段表完整性 ===')
check('三类任务都在表里', () => {
  for (const kind of ['upgrade', 'nginx', 'system']) assert.ok(SUCCESS_STAGES[kind]?.length, kind)
})

console.log(`\n通过 ${passed} 项` + (process.exitCode ? '（有失败）' : '，全部通过'))
