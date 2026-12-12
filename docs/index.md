---
layout: home

hero:
  name: 哔哩助理
  text: Windows 第三方哔哩哔哩客户端
  tagline: 独立维护版
  actions:
    - theme: brand
      text: 安装应用
      link: /install
    - theme: alt
      text: 关于此应用
      link: /about
    - theme: alt
      text: GitHub
      link: https://github.com/MangMax/Bili.Copilot
  image:
    src: /logo-big.png
    alt: 哔哩助理

features:
  - title: 浏览内容
    details: 查看推荐、动态、直播与番剧更新。
    link: /partition
  - title: 播放设置
    details: 调整画质与播放线路，按类别跳过已标注的片段。
    link: /player
  - title: AI 服务
    details: 配置模型服务和提示词。
    link: /ai
---
<style>
:root {
  --vp-home-hero-name-color: transparent;
  --vp-home-hero-name-background: -webkit-linear-gradient(-12deg, #DFC3FC 20%, #FD99D0 60%, #FE508E);

  --vp-home-hero-image-background-image: linear-gradient(160deg, #F3F3F3 50%, #FF79B2 60%, #FEB5FE 80%);
  --vp-home-hero-image-filter: blur(44px);
}

@media (min-width: 640px) {
  :root {
    --vp-home-hero-image-filter: blur(56px);
  }
}

@media (min-width: 960px) {
  :root {
    --vp-home-hero-image-filter: blur(68px);
  }
}
</style>
