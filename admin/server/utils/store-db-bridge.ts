/**
 * 同步桥：把「异步网络数据库驱动」包装成 `db.prepare(...).run/get/all` 的同步接口。
 *
 * 为什么需要：全项目 100+ 处存储调用是同步的（node:sqlite 的形状）。PostgreSQL / MySQL
 * 客户端都是异步的，让业务代码全量改 async 是一次性大手术。这里用
 * worker_threads 跑连接池 + SharedArrayBuffer/Atomics.wait 做同步桥：
 * 主线程阻塞等待，worker 里异步查询，结果 JSON 写回共享缓冲。
 *
 * 协议：
 *   主线程 postMessage { id, kind: 'exec'|'get'|'all'|'run', sql, params }
 *   worker 把 { ok, rows|row|changes|err } 的 JSON 写入 sab[16..]，
 *   在 [8] 写长度、[4] 写状态=1、[0] 写 id 并 notify —— 主线程醒来按 id 校验后读取。
 *
 * ⚠️ 实验性：Atomics.wait 会阻塞事件循环（运维台低并发可接受）。
 * 结果超过缓冲上限会明确报错（NUXT_DB_SAB_MB，默认 8）。
 */
import fs from 'node:fs'
import path from 'node:path'
import { Worker } from 'node:worker_threads'

export interface SyncBridge {
    query(kind: 'exec' | 'get' | 'all' | 'run', sql: string, params: any[]): any
    close(): void
}

export interface SyncBridgeOptions {
    /** worker 脚本源码（CJS；可 require 网络库） */
    workerSource: string
    /** 传给 worker_threads 的 workerData（须可结构化克隆） */
    workerData: Record<string, any>
    /** worker 缓存文件名（同一进程内同名复用） */
    workerName: string
    /** worker 文件落盘目录，默认 <cwd>/data/.cache（测试可指到临时目录） */
    cacheDir?: string
    log?: (msg: string) => void
}

export function createSyncBridge(opts: SyncBridgeOptions): SyncBridge {
    const cacheDir = opts.cacheDir ?? path.join(process.cwd(), 'data', '.cache')
    fs.mkdirSync(cacheDir, { recursive: true })
    const workerFile = path.join(cacheDir, `${opts.workerName}.cjs`)
    fs.writeFileSync(workerFile, opts.workerSource)

    const sabMb = Math.max(4, Number(process.env.NUXT_DB_SAB_MB ?? 8))
    const sab = new SharedArrayBuffer(sabMb * 1024 * 1024)
    const signal = new Int32Array(sab, 0, 1)
    const status = new Int32Array(sab, 4, 1)
    const length = new Int32Array(sab, 8, 1)

    const worker = new Worker(workerFile, {
        workerData: { ...opts.workerData, sab }
    })
    worker.on('error', (e) => opts.log?.(`sync-bridge worker 异常：${e.message}`))

    let seq = 0

    function query(kind: 'exec' | 'get' | 'all' | 'run', sql: string, params: any[]): any {
        const id = ++seq
        Atomics.store(signal, 0, 0)
        worker.postMessage({ id, kind, sql, params })

        for (;;) {
            const w = Atomics.wait(signal, 0, 0)
            if (w === 'not-equal') continue // 竞态：worker 已先写入信号
            if (Atomics.load(signal, 0) !== id) continue

            if (Atomics.load(status, 0) !== 1) {
                throw new Error('数据库同步桥异常状态（worker 未就绪）')
            }

            const len = Atomics.load(length, 0)
            const json = JSON.parse(Buffer.from(sab, 16, len - 16).toString('utf8'))
            if (json.err === 'RESULT_TOO_BIG') {
                throw new Error(`查询结果超出同步桥缓冲，请调大 NUXT_DB_SAB_MB（当前 ${sabMb}MB）`)
            }
            if (!json.ok) throw new Error(`数据库查询失败：${json.err}`)

            if (kind === 'all') return json.rows
            if (kind === 'exec') return { changes: json.changes ?? 0 }
            if (kind === 'run') return { changes: json.changes ?? 0 }
            return json.row
        }
    }

    return {
        query,
        close() {
            try { worker.terminate() } catch { /* 忽略 */ }
        }
    }
}

/**
 * worker 侧公共的「结果回传」片段（两个驱动的 worker 源码都拼上它，
 * 保证协议只有一处实现）。
 */
export const WORKER_POST_SNIPPET = `
function post(id, payload) {
  const json = Buffer.from(JSON.stringify(payload))
  const sab = workerData.sab
  const i32 = new Int32Array(sab, 0, 1)
  const st = new Int32Array(sab, 4, 1)
  const len = new Int32Array(sab, 8, 1)
  if (json.length + 16 > sab.byteLength) {
    const tooBig = Buffer.from(JSON.stringify({ ok: false, err: 'RESULT_TOO_BIG' }))
    const view = new Uint8Array(sab, 16)
    for (let i = 0; i < tooBig.length; i++) view[i] = tooBig[i]
    Atomics.store(len, 0, tooBig.length + 16)
  } else {
    const view = new Uint8Array(sab, 16)
    for (let i = 0; i < json.length; i++) view[i] = json[i]
    Atomics.store(len, 0, json.length + 16)
  }
  Atomics.store(st, 0, 1)
  Atomics.store(i32, 0, id)
  Atomics.notify(i32)
}
`
