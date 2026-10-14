import { listGroups } from '../../../utils/store'

// 已存在的分组名列表（发布分组升级时做输入建议）
export default defineEventHandler(() => {
  return { code: 0, data: listGroups() }
})
