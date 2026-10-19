import { getDeviceNginxInfo, getLatestNginxConfigText } from '../../../utils/store'

// nginx 配置基线：已发布配置 > 设备上报配置 > 无（返回空串，页面提示用户自行编辑下发）。
// 说明：这里**不再内置默认模板** —— 默认 conf 由终端侧 NginxManager 生成，后台只负责展示与下发。
// 后台再维护第二份模板必然漂移：历史事故是兜底端口写死 8082，而终端早已改为 8083，
// 结果"后台点开看到的基线"和"设备实际生效的配置"不是一回事。
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '')
  const deviceInfo = deviceId ? getDeviceNginxInfo(deviceId) : null

  let configText = getLatestNginxConfigText()
  let source = configText ? 'published' : ''

  if (!configText && deviceInfo?.confText) {
    configText = String(deviceInfo.confText)
    source = 'device'
  }

  if (!configText) {
    // 已发布与设备上报都没有：如实返回「无基线」，不用后台模板冒充
    source = 'none'
  }

  return {
    code: 0,
    data: {
      configText,
      source,
      device: deviceInfo
        ? {
            status: deviceInfo.status,
            enabled: deviceInfo.enabled ?? null,
            running: deviceInfo.running ?? null,
            port: deviceInfo.port ?? null,
            rootDir: deviceInfo.rootDir ?? null,
            confPath: deviceInfo.confPath ?? null
          }
        : null
    }
  }
})
