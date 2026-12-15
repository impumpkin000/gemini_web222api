# gemini_web222api
Gemini Web 转接为 OpenAI API

特色
- 单文件运行，无需安装、配置或 Docker
- 支持上传并输入文件
- 支持生成图片
- 支持多账号负载均衡

注意事项
- 虽然程序内置了 Cookie 刷新机制，但长期运行后仍可能失效。建议使用 Chrome 扩展保持 Cookie 有效。
- 本项目基于 Gemini Web 的旧版接口，接口优先级较低，云端可能排队，因此响应可能需要数十秒、数分钟，甚至十几分钟，请耐心等待。
- 建议在无痕模式下打开 Gemini 并登录所需账号，使用 Chrome 扩展同步 Cookie，并保持 Gemini 窗口持续开启。
- 建议仅在本地使用 Chrome 扩展同步 Cookie。Cookie 属于敏感数据，请妥善保管。
