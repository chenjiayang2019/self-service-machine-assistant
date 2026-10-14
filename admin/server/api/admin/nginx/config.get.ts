import { getDeviceNginxInfo, getLatestNginxConfigText } from '../../../utils/store'

function buildDefaultTemplate(port: number, rootDir: string): string {
  const root = rootDir.replace(/\\/g, '/')
  return [
    'worker_processes  1;',
    'error_log  logs/error.log;',
    'pid        logs/nginx.pid;',
    '',
    'events {',
    '    worker_connections  1024;',
    '}',
    '',
    'http {',
    '    include       mime.types;',
    '    default_type  application/octet-stream;',
    '    sendfile      on;',
    '    keepalive_timeout  65;',
    '    client_max_body_size 200m;',
    '',
    '    server {',
    `        listen       ${port};`,
    '        server_name  localhost;',
    `        root        ${root};`,
    '        index       index.html index.htm;',
    '',
    '        # SPA 兜底：未命中文件时回退 index.html（前端路由用）',
    '        location / {',
    '            try_files $uri $uri/ /index.html;',
    '        }',
    '',
    '        location ~* \\.(js|css|png|jpg|jpeg|gif|ico|svg|woff2?|ttf|eot|map)$ {',
    '            expires 7d;',
    '            add_header Cache-Control "public, immutable";',
    '        }',
    '    }',
    '}',
    ''
  ].join('\n')
}

// nginx 配置基线：已发布配置 > 设备上报配置 > 内置默认模板；同时回传设备侧 nginx 运行状态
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
    const port = Number(deviceInfo?.port) || 8082
    const rootDir = String(deviceInfo?.rootDir ?? 'wwwroot')
    configText = buildDefaultTemplate(port, rootDir)
    source = 'template'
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
