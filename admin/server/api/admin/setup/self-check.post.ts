/**
 * 初始化自检：把第 8 步「完成验证」从手打勾变成**真实跑一遍**。
 *
 * 八项检查（每项独立、不互相短路）：
 *   1) schema      —— 库迁移是否就绪（版本追上最新）
 *   2) accounts    —— 是否有至少一个启用的管理员账号
 *   3) permMap     —— 写接口的权限映射是否有遗漏（fail-closed 前的最后一道闸）
 *   4) roles       —— 全部角色（含自定义）引用的权限点是否都在目录里（拼错=静默永不匹配）
 *   5) build       —— .output 是否比源码新（改了代码忘构建是最高频的部署事故）
 *   6) backup      —— 最近一份备份能不能打开且含表（备份「看起来有」≠ 能用）
 *   7) terminalKey —— 硬模式下是否还有终端在缺密钥（防误切）
 *   8) oplog       —— 审计链路是否真的能写能读（写一条自检审计并读回）
 *
 * 任何登录角色都可调用（只读探测 + 一条自检审计）；不要求 accounts.manage。
 */
import fs from 'node:fs'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { db, DB_DRIVER, DATA_DIR } from '../../../utils/store-db'
import { SCHEMA_VERSION } from '../../../utils/migrations'
import { permissionForRequest, PERMISSIONS, LOCKED_ROLE } from '../../../utils/roles'
import { listRoles } from '../../../utils/admin-roles'
import { resolveReadonlyToken, resolveAdminToken } from '../../../utils/admin-token'
import { recordAdminOperation } from '../../../utils/store'
import { identityOf } from '../../../utils/admin-identity'
import { recordSelfCheck } from '../../../utils/store-selfcheck'

export interface CheckItem {
    key: string
    label: string
    ok: boolean
    detail: string
}

function checkSchema(): CheckItem {
    const row = db.prepare('PRAGMA user_version').get() as any
    const v = Number(row?.user_version ?? 0)
    const ok = v >= SCHEMA_VERSION
    return {
        key: 'schema', label: '数据库迁移就绪',
        ok,
        detail: ok ? `schema v${v} 已是最新` : `schema v${v}，落后最新 v${SCHEMA_VERSION}（迁移失败或未跑完）`
    }
}

function checkAccounts(): CheckItem {
    const admins = Number(db.prepare(
        "SELECT COUNT(*) AS c FROM admin_users WHERE role = 'admin' AND enabled = 1"
    ).get()?.c ?? 0)
    const total = Number(db.prepare('SELECT COUNT(*) AS c FROM admin_users').get()?.c ?? 0)
    return {
        key: 'accounts', label: '管理员账号可用',
        ok: admins > 0,
        detail: admins > 0
            ? `共 ${total} 个账号，${admins} 个管理员`
            : '还没有启用的管理员账号——只能用密钥登录（应急通道，不建议长期使用）'
    }
}

function checkPermMap(): CheckItem {
    // 扫描 server/api/admin 下的写接口文件，看「路径 → 权限点」映射是否覆盖到每一个。
    // fail-closed 会拦住它们，但那是「新增接口忘登记」的事后补救，这里让它在自检里暴露。
    const apiRoot = path.join(process.cwd(), 'server', 'api', 'admin')
    const unmapped: string[] = []
    const walk = (dir: string) => {
        for (const name of fs.readdirSync(dir, { withFileTypes: true })) {
            const full = path.join(dir, name.name)
            if (name.isDirectory()) { walk(full); continue }
            const m = /^(.+)\.(post|patch|delete|put)\.ts$/.exec(name.name)
            if (!m) continue
            const rel = full.slice(apiRoot.length).replace(/\\/g, '/')
            const route = '/api/admin' + rel.replace(/\.(post|patch|delete|put)\.ts$/, '')
            const perm = permissionForRequest(m[2], route)
            if (perm === 'UNMAPPED') unmapped.push(route)
        }
    }
    try { if (fs.existsSync(apiRoot)) walk(apiRoot) } catch { /* 扫不到就跳过 */ }
    return {
        key: 'permMap', label: '写接口权限映射无遗漏',
        ok: unmapped.length === 0,
        detail: unmapped.length === 0
            ? '所有写接口都有权限点映射'
            : `未登记权限点的写接口：${unmapped.join('、')}（这些只有管理员能调，编辑/只读会 403）`
    }
}

function checkRoles(): CheckItem {
    // 数据库里的角色（含自定义）引用的权限点必须都在目录里：拼错一个字母（如 publish.ngnix）
    // 不会报错，只会「这个角色永远没这个权限」—— 在这里兜住。
    const roles = listRoles()
    const bad: string[] = []
    for (const role of roles) {
        for (const perm of role.permissions) {
            if (!(perm in PERMISSIONS)) bad.push(`${role.key}:${perm}`)
        }
    }
    const emptyBuiltin = roles
        .filter(r => r.builtin && r.permissions.length === 0)
        .map(r => r.key)
    const admin = roles.find(r => r.key === LOCKED_ROLE)
    const ok = bad.length === 0 && emptyBuiltin.length === 0 && !!admin?.locked
    return {
        key: 'roles', label: '角色权限点自洽',
        ok,
        detail: ok
            ? `${roles.length} 个角色引用的权限点全部存在于目录（共 ${Object.keys(PERMISSIONS).length} 个权限点）`
            : [
                bad.length ? `未定义的权限点：${bad.join('、')}` : '',
                emptyBuiltin.length ? `空权限的内置角色：${emptyBuiltin.join('、')}` : '',
                admin?.locked ? '' : '内置管理员角色缺失或未锁定（可通过重启服务自动补回）'
            ].filter(Boolean).join('；')
    }
}

function checkBuild(): CheckItem {
    const outFile = path.join(process.cwd(), '.output', 'server', 'index.mjs')
    if (!fs.existsSync(outFile)) {
        return { key: 'build', label: '构建产物新鲜', ok: false, detail: '.output/server/index.mjs 不存在（还没构建）' }
    }
    const outMtime = fs.statSync(outFile).mtimeMs
    const roots = ['server', 'pages', 'layouts', 'composables', 'plugins']
    let latest = 0
    let latestFile = ''
    const walk = (dir: string) => {
        for (const name of fs.readdirSync(dir, { withFileTypes: true })) {
            const full = path.join(dir, name.name)
            if (name.isDirectory()) {
                if (!['node_modules', '.nuxt', '.output', 'data'].includes(name.name)) walk(full)
                continue
            }
            if (!/\.(ts|vue|js|mjs)$/.test(name.name)) continue
            const mt = fs.statSync(full).mtimeMs
            if (mt > latest) { latest = mt; latestFile = full }
        }
    }
    try {
        for (const r of roots) {
            const d = path.join(process.cwd(), r)
            if (fs.existsSync(d)) walk(d)
        }
    } catch { /* 忽略 */ }

    const stale = latest > outMtime + 1000
    return {
        key: 'build', label: '构建产物不比源码旧',
        ok: !stale,
        detail: stale
            ? `源码 ${path.basename(latestFile)} 比构建产物新——请先 pnpm -C admin build 再重启`
            : `构建产物新于最近源码改动（${new Date(outMtime).toLocaleString()}）`
    }
}

function checkBackup(): CheckItem {
    if (DB_DRIVER !== 'sqlite') {
        return {
            key: 'backup', label: '备份可读',
            ok: true,
            detail: `当前引擎 ${DB_DRIVER}：请用 pg_dump / mysqldump 验证备份（本站不覆盖该路径）`
        }
    }
    const dir = path.join(DATA_DIR, 'backups')
    try {
        const files = fs.readdirSync(dir).filter(f => /^admin-db-.*\.db$/.test(f)).sort()
        if (!files.length) {
            return { key: 'backup', label: '备份可读', ok: false, detail: 'backups/ 里还没有任何快照（点「立即备份」先备一份）' }
        }
        const latest = files[files.length - 1]
        const target = path.join(dir, latest)
        // 注意：Nitro 产物是 ESM，运行时没有 require（曾在这里踩过一次「读取备份失败：require is not defined」）
        const check = new DatabaseSync(target, { readOnly: true })
        let tables = 0
        try {
            tables = Number((check.prepare("SELECT COUNT(*) AS c FROM sqlite_master WHERE type='table'").get() as any)?.c ?? 0)
        } finally {
            check.close()
        }
        return {
            key: 'backup', label: '最近备份可读',
            ok: tables > 0,
            detail: tables > 0
                ? `${latest}：能打开，${tables} 张表`
                : `${latest}：打不开或没有表（快照损坏？）`
        }
    } catch (err: any) {
        return { key: 'backup', label: '备份可读', ok: false, detail: `读取备份失败：${err?.message}` }
    }
}

function checkTerminalKey(): CheckItem {
    const flag = path.join(DATA_DIR, 'terminal-key-required')
    const hard = fs.existsSync(flag)
    const since = new Date(Date.now() - 7 * 86400_000).toISOString()
    const missing = Number(db.prepare(
        "SELECT COUNT(*) AS c FROM admin_op_logs WHERE action LIKE '%终端密钥缺失%' AND ts >= ?"
    ).get(since)?.c ?? 0)
    const ok = !hard || missing === 0
    return {
        key: 'terminalKey', label: '终端密钥模式与集群匹配',
        ok,
        detail: hard
            ? (missing === 0 ? '硬模式且近 7 天无缺失审计' : `硬模式但近 7 天还有 ${missing} 条缺失审计——旧终端可能失联，建议切回软模式`)
            : `软模式（缺密钥放行+审计）；近 7 天缺失审计 ${missing} 条，归零后可切硬模式`
    }
}

function checkOplog(): CheckItem {
    try {
        recordAdminOperation({
            method: 'POST', path: '/api/admin/setup/self-check',
            action: '初始化·自检', ok: true, statusCode: 200
        })
        const c = Number(db.prepare(
            "SELECT COUNT(*) AS c FROM admin_op_logs WHERE action = '初始化·自检'"
        ).get()?.c ?? 0)
        return {
            key: 'oplog', label: '审计链路可写可读',
            ok: c > 0,
            detail: c > 0 ? `自检审计已写入（累计 ${c} 条自检记录）` : '写入后没查到（审计写入异常）'
        }
    } catch (err: any) {
        return { key: 'oplog', label: '审计链路可写可读', ok: false, detail: err?.message ?? '审计写入失败' }
    }
}

export default defineEventHandler((event) => {
    // 密钥文件可读也算一项前置检查（master / readonly 文件缺失本身不致命，但配置错了要知道）
    const tokenDetail = [
        resolveAdminToken() ? '管理密钥可用' : '管理密钥缺失',
        resolveReadonlyToken() ? '只读令牌已配置' : '只读令牌未配置（可选）'
    ].join('；')

    const items: CheckItem[] = [
        checkSchema(),
        checkAccounts(),
        checkPermMap(),
        checkRoles(),
        checkBuild(),
        checkBackup(),
        checkTerminalKey(),
        checkOplog()
    ]

    const ok = items.every(i => i.ok)
    // 历史留痕：页面要能看「最近一直绿」还是「刚变绿」，只留最后一次不够
    try {
        recordSelfCheck({ ok, actor: identityOf(event)?.actor ?? '', items })
    } catch { /* 留痕失败不影响自检结论 */ }

    return {
        code: 0,
        data: {
            ok,
            items,
            tokenDetail,
            finishedAt: new Date().toISOString()
        }
    }
})
