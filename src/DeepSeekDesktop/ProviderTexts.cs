using DeepSeekDesktop.Core;

namespace DeepSeekDesktop;

internal static class ProviderTexts
{
    public static string BuddyLoginHelp(string provider) => provider == Providers.CodeBuddy
        ? "使用微信或手机号在国内官方网页授权。每次启用一个国内账号；无需安装 CodeBuddy 或 WorkBuddy，授权后可关闭浏览器。"
        : "在国际版官方网页通过 Google 等方式授权。每次启用一个国际账号；无需安装 WorkBuddy，授权后可关闭浏览器。";

    public static string CredentialHelpButtonLabel(string provider) => provider switch
    {
        Providers.DeepAi => "DeepAI 登录说明",
        Providers.CodeBuddy or Providers.WorkBuddy => "Buddy 登录说明",
        Providers.Grok => "Grok 登录说明",
        Providers.Qingyan => "如何获取登录态",
        _ => "如何获取 device_id"
    };

    public static string ModelHint(Settings settings) => settings.Provider switch
    {
        Providers.DeepAi => $"默认测试模型：{settings.Model}；客户端模型请使用 /v1/models 返回的 ID（仅 Responses 模型请走 /v1/responses）。",
        Providers.CodeBuddy or Providers.WorkBuddy => $"默认测试模型：{settings.Model}；客户端模型请使用当前账号目录中的 ID。",
        Providers.Grok => $"默认测试模型：{settings.Model}；客户端可选择 /v1/models 中的其他预设。",
        _ => $"模型：{settings.Model}（网页端当前默认模式）"
    };

    public static string StartupHint(string provider) => provider switch
    {
        Providers.DeepAi => "启动只读取模型目录，不发送对话或自动签到。额度与模型权限以官方账号及实际调用为准；工具由客户端执行。",
        Providers.CodeBuddy or Providers.WorkBuddy => "启动只刷新授权和读取模型目录，不发送对话。积分、限免和模型权限以官方账号及实际调用为准；工具由客户端执行。",
        Providers.Grok => "Grok 使用 OAuth 授权及官方 CLI 通道；启动不发送对话。模型目录为预设，订阅资格、模型权限和额度以实际调用为准。",
        Providers.Qingyan => "清言启动仅校验登录态，不发送对话。支持文本和工具调用兼容适配，MCP 由客户端执行；暂不支持图片。",
        _ => "DeepSeek 启动会登录启用账号，并发送后端自带的健康检查消息。"
    };

    public static string InitialModelCatalogStatus(string provider) => provider == Providers.DeepAi
        ? "登录或保存 Api-Key 后可获取 DeepAI Code 模型目录；此操作不发送对话或签到。"
        : "登录后可获取当前地区的模型目录；此操作不发送对话。";

    public static (string Title, string Body) CredentialHelpDialog(string provider) => provider switch
    {
        Providers.DeepAi => (
            "DeepAI Code 登录说明",
            "填写账号名称后点击“浏览器登录 DeepAI Code”，在 DeepAI 官方页面完成授权，本机回环回调会自动换取并加密保存 Api-Key；也可直接在下方手动填写自己的 Api-Key 后点击“保存账号”。\n\n本程序不依赖 DeepAI Code 官方客户端或 Node，也不会读取 ~/.deepai-code 下的凭据文件。每次启用一个账号，仅使用本机真实设备 UUID 的 SHA-256 哈希作为机器指纹，不伪造多设备绕过额度。\n\n启动与目录查询不发送对话，也不在后台自动签到；仅在你点击“查询 Theos 额度”时访问 /theos。若上游升级协议车道（426）、判定出口网络为 VPN（not_available）或强制校验客户端自证头，请查看文档或更新程序。"
        ),
        Providers.CodeBuddy or Providers.WorkBuddy => (
            "Buddy 浏览器登录",
            "填写账号名称后点击登录，在官方网页完成授权。国内版使用微信或手机号，国际版支持 Google 等方式。授权加密保存在当前 Windows 用户下，到期按需刷新；授权完成后可关闭浏览器。\n\n无需安装 WorkBuddy、CodeBuddy、Harness 或 Node。每个平台每次启用一个账号，国内与国际凭据分别保存。\n\n“获取账号模型列表”和“查询积分余额”只读取当前账号信息，不发送对话、不领取奖励。模型权限、积分和免费活动由官方账号决定。"
        ),
        Providers.Grok => (
            "Grok OAuth 登录",
            "填写账号名称后点击“登录 / 重新登录 Grok”，在 xAI 官方页面完成授权。无需粘贴 Token；本程序不读取 Cherry Studio 或 Grok CLI 的登录文件。\n\n回调仅监听本机 127.0.0.1:56121；若其他程序正在登录 Grok，请先完成或取消它。可随时点击“取消登录”。\n\n本地模型列表是预设目录，实际权限与订阅额度以官方账号和调用结果为准。每次启用一个 Grok 账号。"
        ),
        Providers.Qingyan => (
            "清言登录态",
            "在你自己的浏览器登录 https://chatglm.cn，确认可以正常对话。\n\n按 F12 → Application（应用）→ Cookies 或 Local Storage，查找 chatglm_refresh_token，复制其值到本程序的清言 refresh token 输入框。不要复制 chatglm_token（短期访问令牌）。\n\n本程序不会读取浏览器数据。登录态按 Windows 用户加密保存；上游轮换令牌时自动保存新值。不要把 Token 发到聊天、截图或公开 Issue。\n\n如果该字段不存在，请先退出并重新登录网页；网页字段可能发生变化。"
        ),
        _ => (
            "设备信息",
            "本版本需要已有 DeepSeek 账号的真实 device_id。\n\n在浏览器登录 chat.deepseek.com，开发者工具 → Network 中查看 users/login 请求体里的 device_id。每个账号分别获取。\n\n上游接口可能改变；若找不到该字段或登录触发验证码，本版本暂无法自动处理。不要把密码、Token 或 device_id 发到聊天或公开 Issue。\n\n更完整步骤见发布包的 README.md。"
        )
    };
}
