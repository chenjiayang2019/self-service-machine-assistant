/**
 * 角色 / 权限点目录（账号管理页的角色下拉与权限矩阵展示用）。
 *
 * 角色来自数据库（可自定义），权限点仍是代码里的目录。
 */
import { PERMISSIONS } from '../../../utils/roles'
import { roleCatalog } from '../../../utils/admin-roles'

export default defineEventHandler(() => {
    return {
        code: 0,
        data: {
            permissions: PERMISSIONS,
            roles: roleCatalog()
        }
    }
})
