# DeepAI Code 原生接入

## 登录和运行

本程序直接通过 C# 访问 DeepAI Code 的认证与模型服务（`https://api.deepai.org/deepai_code/*`）。安装后不依赖 DeepAI Code 官方桌面端、Node 或浏览器常驻，也不读取 `~/.deepai-code` 等其他软件的本地凭据文件。

支持两种登录方式：

1. **浏览器 OAuth / PKCE 登录（推荐）**：停止本地服务，在服务概览选择 `DeepAI Code`，到账号管理填写账号名称，点击“浏览器登录 DeepAI Code”。程序会在本机回环地址（`127.0.0.1` 随机端口）启动临时回调服务，在官方登录页完成授权后自动通过 `/deepai_code/desktop_auth/exchange/v2/`（若 404 则回退 `/exchange/`）换取并加密保存 `Api-Key`。如浏览器未自动跳回，可直接粘贴完整回调地址或其中的 `code` 到临时授权码框点击“完成登录”。
2. **手动填写 Api-Key**：在账号管理页面下方直接填写自己的 DeepAI Code `Api-Key`，点击“保存账号”即可。修改其他字段时留空表示保留原值。

每次启用一个 DeepAI Code 账号；凭据使用 Windows DPAPI 加密保存。

## 接口与能力

本地服务仅监听 `127.0.0.1`，继续使用本程序独立生成的本地 API Key；上游 `Api-Key` 不会透传给调用本地 API 的客户端。

- `GET /v1/models`：返回上游 `/deepai_code/models` 下发的动态模型目录，并标注免费（`0` Theos）与付费（`N Theos/次`）以及接口类型（`chat` 或 `responses`）。启动时仅读取模型目录，不发送对话，也不调用 `/theos`。
- `POST /v1/chat/completions`：文本流式与非流式、思考内容（自动归一化上游 `reasoning` / `reasoning_content`）、函数工具声明与结果回传。仅支持 `/v1/responses` 的模型（如 `gpt-6.2-astra`）在此接口会明确返回 400 提示。
- `POST /v1/responses`：常规对话模型自动桥接至 `/deepai_code/chat/completions` 并输出标准 Responses 事件；标记为 `api=openai-responses` 的模型直接转发至上游 `/deepai_code/responses`（流式模式下先完成工具调用与参数校验再下发事件）。客户端需使用 `store: false` 并回传完整 `input`，不支持 `previous_response_id`；缺少 `encrypted_content` 的历史 `reasoning` 项会在发往无存储上游前自动剔除。
- MCP / Exa 等外部工具继续由原客户端执行；本程序仅转发函数工具调用。当前与 WorkBuddy 一致，仅适配文本及函数工具，图片、音频、文件与结构化输出约束会明确拒绝。

## 额度查询与协议边界

- **仅手动查询额度**：与 WorkBuddy 一致，本程序不做自动签到、后台保活、批量注册或号池轮询。仅在你手动点击“查询 Theos 额度”时访问一次 `GET /deepai_code/theos` 并展示余额、本次发放额度与刷新时间。
- **真实机器指纹**：`X-DeepAI-Code-Machine` 使用本机真实设备标识（Windows 通过 Win32 API 直接读取 SMBIOS Type 1 UUID，占位值时回落到注册表 `MachineGuid`，不拉起外部 PowerShell 进程）的 lowercase SHA-256 哈希，原始硬件 UUID 不上传也不落盘；不伪造多设备指纹绕过每日设备配额。
- **已知上游限制与风险**：
  - **车道版本（426）**：当前默认发送 `X-DeepAI-Code-Theos: 8`。上游抬升车道版本时会返回 `426`，需更新本程序协议版本。
  - **自证头 `X-DeepAI-Code-Proof`**：官方桌面端 0.3.52+ 引入了由随包原生二进制结合私有构建密钥生成的自证头；本程序不捆绑也不复制官方专有 helper，不发送该头。如果未来上游强制校验该头，原生接入可能会被拒绝或受限。
  - **出口网络 / VPN 判定（`not_available`）**：上游会对部分机房或 VPN 出口返回 `401 not_available`（按出口 IP 判定，不属于 Api-Key 失效），此时需切换网络或调整连接设置中的代理地址。
  - **社交账号与上下文上限**：上游历史上曾收紧非 Google/Apple 社交账号推理（`social_login_required`），且社区实测超大请求体（约 196 KB 以上）可能被上游静默截断。

## 来源与验证

协议参考 [2951461586/DeepAICode2API](https://github.com/2951461586/DeepAICode2API)（固定提交 `eb53a87b1bbc7c974428ec3a800481c49828e411`，MIT）与 [REALOIYO/dsh-deepai-connector](https://github.com/REALOIYO/dsh-deepai-connector)（MIT）。仅参考其公开的端点、请求头、PKCE 登录与错误语义，在 C# 中独立实现，未引入其运行时、号池、批量注册或自动签到功能。版权与许可证见根目录 `THIRD-PARTY-NOTICES.md`。

`dotnet run --project tests/DeepSeekDesktop.DeepAiChecks -c Release` 使用模拟 HTTP 响应与本地回环服务验证 OAuth/PKCE、机器指纹过滤、错误映射、模型目录、手动额度查询、Chat/Responses 流式与非流式及函数工具闭环，不读取真实凭据、不访问真实上游、不消耗额度。真实网页登录、出口网络可用性、模型权限与额度消耗仍需用户在本机登录后确认。
