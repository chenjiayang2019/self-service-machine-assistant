/**
 * 角色 / 权限点目录（账号管理页的权限矩阵展示用，纯静态数据）。
 */
import { PERMISSIONS, ROLE_PRESETS } from '../../../utils/roles'

export default defineEventHandler(() => {
    return {
        code: 0,
        data: {
            permissions: PERMISSIONS,
            roles: ROLE_PRESETS
        }
    }
})
