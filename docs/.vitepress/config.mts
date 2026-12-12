import { defineConfig } from 'vitepress'

const repo = 'https://github.com/MangMax/Bili.Copilot'

export default defineConfig({
  title: '哔哩助理',
  lang: 'zh-Hans',
  description: '适用于 Windows 的第三方哔哩哔哩客户端，独立维护版',
  lastUpdated: true,
  cleanUrls: true,
  metaChunk: true,
  head: [
    ['link', { rel: 'icon', type: 'image/svg+xml', href: '/logo-small.svg' }],
    ['link', { rel: 'icon', type: 'image/png', href: '/logo-small.png' }],
    ['meta', { name: 'theme-color', content: '#FF578D' }],
    ['meta', { property: 'og:type', content: 'website' }],
    ['meta', { property: 'og:locale', content: 'zh_CN' }],
    ['meta', { property: 'og:title', content: '哔哩助理 | Windows 第三方哔哩哔哩客户端' }],
    ['meta', { property: 'og:site_name', content: '哔哩助理' }],
  ],
  themeConfig: {
    logo: { src: '/logo-small.svg', width: 24, height: 24 },
    socialLinks: [{ icon: 'github', link: repo }],
    nav: [
      { text: '下载应用', link: `${repo}/releases` },
      { text: '播放设置', link: '/player' },
      { text: 'AI 服务', link: '/ai' },
      { text: '常见问题', link: '/faq' },
    ],
    sidebar: [
      {
        text: '概览',
        items: [
          { text: '关于项目', link: '/about' },
          { text: '安装应用', link: '/install' },
          { text: '账户登录', link: '/sign-in' },
          { text: '功能模块', link: '/partition' },
          { text: '常见问题', link: '/faq' },
          { text: '隐私策略', link: '/privacy' },
        ],
      },
      {
        text: '设置',
        items: [
          { text: '播放与空降助手', link: '/player' },
          { text: '播放器控制', link: '/player-custom' },
          { text: '弹幕', link: '/danmaku' },
          { text: 'AI 服务', link: '/ai' },
        ],
      },
    ],
    editLink: { pattern: `${repo}/edit/master/docs/:path`, text: '在 GitHub 上编辑此页面' },
    footer: {
      message: '基于 GPLv3 许可发布',
      copyright: `版权所有 © 2024-${new Date().getFullYear()} 云之幻`,
    },
    docFooter: { prev: '上一页', next: '下一页' },
    outline: { label: '页面导航' },
    lastUpdated: { text: '最后更新于', formatOptions: { dateStyle: 'short', timeStyle: 'medium' } },
    langMenuLabel: '多语言',
    returnToTopLabel: '回到顶部',
    sidebarMenuLabel: '菜单',
    darkModeSwitchLabel: '主题',
    lightModeSwitchTitle: '切换到浅色模式',
    darkModeSwitchTitle: '切换到深色模式',
  },
})
