using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeepSeekDesktop.Core;
using DeepSeekDesktop.Gateway;

int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
async Task RejectAsync(Func<Task> action, int status, string message)
{
    try { await action(); }
    catch (UpstreamException ex) when (ex.Status == status) { checks++; return; }
    throw new Exception(message);
}
void RejectArg(Action action, string message)
{
    try { action(); }
    catch (ArgumentException) { checks++; return; }
    throw new Exception(message);
}

int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

HttpResponseMessage JsonResponse(HttpStatusCode status, string json)
    => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

HttpResponseMessage SseResponse(params string[] events)
{
    var body = new StringBuilder();
    foreach (string frame in events) body.Append("data: ").Append(frame).Append("\n\n");
    return new(HttpStatusCode.OK) { Content = new StringContent(body.ToString(), Encoding.UTF8, "text/event-stream") };
}

// 1. Machine fingerprint rules: filter placeholder UUIDs, hash lowercase UTF-8, deterministic.
Check(DeepAiMachine.Fingerprint("") == "", "Empty machine ID must yield empty fingerprint.");
Check(DeepAiMachine.Fingerprint("00000000-0000-0000-0000-000000000000") == "", "All-zero placeholder UUID must be filtered.");
Check(DeepAiMachine.Fingerprint("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF") == "", "All-F placeholder UUID must be filtered.");
Check(DeepAiMachine.Fingerprint("03000200-0400-0500-0006-000700080009") == "", "Firmware placeholder UUID must be filtered.");
string fp1 = DeepAiMachine.Fingerprint("  11111111-2222-3333-4444-555555555555  ");
string fp2 = DeepAiMachine.Fingerprint("11111111-2222-3333-4444-555555555555");
Check(fp1.Length == 64 && fp1 == fp2 && fp1.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), "Real machine UUID must normalize and hash to 64 lowercase hex chars.");

// 2. OAuth/PKCE browser login, state validation, v2/404 fallback, retry on 503, identity validation, manual code submission.
{
    var product = new DeepAiProduct("https://deepai-fixture.invalid");
    var exchangeRequests = new List<(string Path, string Body)>();
    int v2Attempts = 0;
    using var mockHttp = new HttpClient(new StubHandler(async (req, ct) =>
    {
        string body = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : "";
        exchangeRequests.Add((req.RequestUri!.AbsolutePath, body));
        if (req.RequestUri.AbsolutePath == "/deepai_code/desktop_auth/exchange/v2/")
        {
            v2Attempts++;
            if (v2Attempts == 1) return JsonResponse(HttpStatusCode.ServiceUnavailable, """{"error":"busy"}""");
            return JsonResponse(HttpStatusCode.OK, """{"api_key":"12345678-1234-1234-1234-123456789abc","username":"fixture-user","is_pro":false,"account_id":"123456","legacy_account_ids":["0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"]}""");
        }
        return JsonResponse(HttpStatusCode.NotFound, "{}");
    }));
    var oauth = new DeepAiOAuth(mockHttp, product, retryBaseDelay: TimeSpan.FromMilliseconds(1));
    Uri? opened = null;
    using var callbackClient = new HttpClient();
    var creds = await oauth.LoginAsync(async uri =>
    {
        opened = uri;
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
        string state = q["state"].ToString(), port = q["port"].ToString(), challenge = q["code_challenge"].ToString(), method = q["code_challenge_method"].ToString();
        Check(uri.AbsolutePath == "/deepai_code/desktop_auth/", "Authorize URL must target /deepai_code/desktop_auth/.");
        Check(state.Length == 64 && state.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), "OAuth state must be 64 lowercase hex chars.");
        Check(challenge.Length == 43 && method == "S256", "PKCE S256 challenge must be 43 base64url chars.");
        using var bad = await callbackClient.GetAsync($"http://127.0.0.1:{port}/auth-callback?code=fixture-code&state=wrong-state");
        Check(bad.StatusCode == HttpStatusCode.BadRequest, "Mismatched state must be rejected.");
        using var good = await callbackClient.GetAsync($"http://127.0.0.1:{port}/auth-callback?code=fixture-code-123&state={state}");
        Check(good.StatusCode == HttpStatusCode.OK, "Matching callback must succeed.");
    }, CancellationToken.None);
    Check(opened != null && creds.ApiKey == "12345678-1234-1234-1234-123456789abc" && creds.Username == "fixture-user" && !creds.IsPro, "OAuth exchange must parse credentials after 503 retry.");
    Check(exchangeRequests.Count == 2 && exchangeRequests.All(r => r.Path == "/deepai_code/desktop_auth/exchange/v2/" && r.Body.Contains("code_verifier")), "PKCE exchange must target v2/ with code_verifier and retry on 503.");

    // v2/ 404 fallback to legacy /exchange/
    var fallbackPaths = new List<string>();
    using var fallbackHttp = new HttpClient(new StubHandler((req, _) =>
    {
        fallbackPaths.Add(req.RequestUri!.AbsolutePath);
        if (req.RequestUri.AbsolutePath.EndsWith("/v2/")) return Task.FromResult(JsonResponse(HttpStatusCode.NotFound, "{}"));
        return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"key":"abcdef01-2345-6789-abcd-ef0123456789","username":"legacy-user","is_pro":true}"""));
    }));
    var fallbackOauth = new DeepAiOAuth(fallbackHttp, product, retryBaseDelay: TimeSpan.FromMilliseconds(1));
    var legacyCreds = await fallbackOauth.ExchangeAsync("code-legacy", "verifier-01234567890123456789012345678901234", CancellationToken.None);
    Check(legacyCreds.ApiKey == "abcdef01-2345-6789-abcd-ef0123456789" && legacyCreds.IsPro && fallbackPaths.SequenceEqual(["/deepai_code/desktop_auth/exchange/v2/", "/deepai_code/desktop_auth/exchange/"]), "404 on exchange/v2/ must fall back immediately to exchange/.");

    // Manual code submission fallback when browser cannot reach loopback
    using var manualHttp = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"api_key":"99999999-1111-2222-3333-444444444444"}"""))));
    var manualOauth = new DeepAiOAuth(manualHttp, product, retryBaseDelay: TimeSpan.FromMilliseconds(1));
    DeepAiLoginInput? manualInput = null;
    var manualCreds = await manualOauth.LoginAsync(_ =>
    {
        Check(manualInput != null && manualInput.CanSubmit && manualInput.SubmitCode("manual-fixture-code"), "Manual code input must be available during login.");
        return Task.CompletedTask;
    }, CancellationToken.None, input => manualInput = input);
    Check(manualCreds.ApiKey == "99999999-1111-2222-3333-444444444444", "Manual code submission must complete exchange.");

    // Malformed account_id / legacy_account_ids must be rejected
    using var badIdHttp = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"api_key":"12345678-1234-1234-1234-123456789abc","account_id":"not-digits"}"""))));
    await RejectAsync(() => new DeepAiOAuth(badIdHttp, product).ExchangeAsync("c", "v", CancellationToken.None), 502, "Malformed account_id must be rejected.");
    using var orphanLegacyHttp = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"api_key":"12345678-1234-1234-1234-123456789abc","legacy_account_ids":["0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"]}"""))));
    await RejectAsync(() => new DeepAiOAuth(orphanLegacyHttp, product).ExchangeAsync("c", "v", CancellationToken.None), 502, "legacy_account_ids without account_id must be rejected.");
}

// 3. Error mapping checks (including 426 lane, 401 not_available vs auth_required, 403 policies, 409 session_busy, 302 redirect, 400 body retry).
{
    var product = new DeepAiProduct("https://deepai-fixture.invalid");
    var account = new Account { Provider = Providers.DeepAi, Name = "Fixture", AccessToken = "fixture-deepai-key-0123456789" };
    async Task CheckStatus(HttpStatusCode upstream, string body, int expected)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(JsonResponse(upstream, body))));
        var client = new DeepAiClient(http, account, product, fp1);
        await RejectAsync(() => client.FetchBalanceAsync(CancellationToken.None), expected, $"Upstream {upstream} {body} must map to {expected}.");
    }
    await CheckStatus(HttpStatusCode.UpgradeRequired, """{"error":{"code":"lane_version_unsupported"}}""", 426);
    await CheckStatus(HttpStatusCode.Unauthorized, """{"error":{"code":"auth_required"}}""", 401);
    await CheckStatus(HttpStatusCode.Unauthorized, """{"error":{"code":"not_available","message":"DeepAI is not available with a VPN."}}""", 403);
    await CheckStatus(HttpStatusCode.Forbidden, """{"error":{"code":"social_login_required"}}""", 403);
    await CheckStatus(HttpStatusCode.Forbidden, """{"error":{"code":"email_unverified"}}""", 403);
    await CheckStatus(HttpStatusCode.Forbidden, """{"error":{"code":"network_bound"}}""", 429);
    await CheckStatus(HttpStatusCode.Forbidden, """{"error":{"code":"theos_exhausted"}}""", 402);
    await CheckStatus(HttpStatusCode.Forbidden, """{"error":{"code":"check_in_refused"}}""", 429);
    await CheckStatus(HttpStatusCode.Conflict, """{"error":{"code":"session_busy"}}""", 429);
    await CheckStatus(HttpStatusCode.BadRequest, """{"error":{"code":"machine_required"}}""", 400);
    await CheckStatus(HttpStatusCode.Found, "", 502);

    // 400 "This request cannot be accepted." retries once with sanitized desktop body
    int chatAttempts = 0;
    using var retryHttp = new HttpClient(new StubHandler((_, _) =>
    {
        chatAttempts++;
        if (chatAttempts == 1) return Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, """{"error":{"code":"invalid_request_error","message":"This request cannot be accepted."}}"""));
        return Task.FromResult(SseResponse(
            """{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}""",
            "[DONE]"));
    }));
    var retryClient = new DeepAiClient(retryHttp, account, product, fp1);
    var frames = new List<JsonObject>();
    await foreach (var f in retryClient.ChatEventsAsync(new JsonObject { ["model"] = "glm-5.3-flash", ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "hi" }) }, CancellationToken.None))
        frames.Add(f);
    Check(chatAttempts == 2 && frames.Count == 2, "400 body-shape rejection must retry once with sanitized desktop chat payload.");
}

// 4. Full local DeepAiGateway contract checks: startup (models only, no /theos or chat), headers, models, balance, chat stream/non-stream/reasoning/tools, responses (chat-bridged + native), security, queue, hourly quota.
{
    int port = FreePort();
    var settings = new Settings
    {
        Provider = Providers.DeepAi,
        Port = port,
        HourlyQuota = 20,
        DeepAiModel = "glm-5.3-flash",
        Accounts = [new Account { Provider = Providers.DeepAi, Name = "DeepAI Fixture", AccessToken = "fixture-deepai-key-0123456789" }]
    };
    var seenPaths = new List<string>();
    var seenInstances = new HashSet<string>();
    string? lastChatBody = null;
    string? lastResponsesBody = null;
    var product = new DeepAiProduct("https://deepai-fixture.invalid");

    var handler = new StubHandler(async (req, ct) =>
    {
        seenPaths.Add(req.RequestUri!.AbsolutePath);
        Check(!req.Headers.Contains("Authorization"), "DeepAI upstream requests must use Api-Key, never Authorization.");
        Check(req.Headers.TryGetValues(DeepAiProduct.HeaderKey, out var keys) && keys.Single() == "fixture-deepai-key-0123456789", "Api-Key header must match saved account.");
        Check(req.Headers.TryGetValues(DeepAiProduct.HeaderLane, out var lanes) && lanes.Single() == DeepAiProduct.LaneVersion, "Lane header must be 8.");
        Check(req.Headers.TryGetValues(DeepAiProduct.HeaderMachine, out var machines) && machines.Single() == fp1, "Machine fingerprint header must be sent.");
        Check(req.Headers.TryGetValues(DeepAiProduct.HeaderInstance, out var instances), "Instance header must be sent.");
        string inst = instances!.Single();
        Check(inst.Length == 32 && inst.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), "Instance header must be 32 lowercase hex chars.");
        seenInstances.Add(inst);
        Check(!req.Headers.Contains(DeepAiProduct.HeaderProof), "X-DeepAI-Code-Proof must never be forged or sent.");
        Check(req.Headers.UserAgent.ToString() == "node", "User-Agent must match desktop Node fetch.");

        if (req.RequestUri.AbsolutePath == "/deepai_code/models")
        {
            return JsonResponse(HttpStatusCode.OK, """
            {
              "default": "glm-5.3-flash",
              "models": [
                {"id":"glm-5.3-flash","name":"GLM 5.3 Flash","reasoning":true,"input":["text","image"],"contextWindow":320000,"maxTokens":131072,"theosPerRequest":"0"},
                {"id":"deepseek-v4.1-flash","name":"DeepSeek V4.1 Flash","reasoning":true,"input":["text"],"contextWindow":320000,"maxTokens":131072,"theosPerRequest":"0"},
                {"id":"gpt-6.2-astra","name":"GPT-6.2 Astra","reasoning":true,"input":["text","image"],"contextWindow":320000,"maxTokens":128000,"theosPerRequest":"40","api":"openai-responses"}
              ]
            }
            """);
        }
        if (req.RequestUri.AbsolutePath == "/deepai_code/theos")
        {
            Check(!req.Headers.Contains("X-DeepAI-Code-Check-In"), "Manual balance query must not loop check-in headers.");
            return JsonResponse(HttpStatusCode.OK, """{"enabled":true,"balance":"123.50000","granted":"200.00000","refresh_at":"2026-12-05T01:35:13+00:00","lane_version":8}""");
        }
        if (req.RequestUri.AbsolutePath == "/deepai_code/chat/completions")
        {
            lastChatBody = await req.Content!.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(lastChatBody);
            var messages = doc.RootElement.GetProperty("messages");
            Check(messages[0].GetProperty("role").GetString() == "system", "Upstream chat requests must always start with a system message.");
            Check(doc.RootElement.GetProperty("store").GetBoolean() == false, "Upstream chat requests must set store=false.");
            bool hasTools = doc.RootElement.TryGetProperty("tools", out _);
            if (hasTools)
            {
                return SseResponse(
                    """{"choices":[{"index":0,"delta":{"reasoning":"checking weather"},"finish_reason":null}]}""",
                    """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"get_weather","arguments":"{\"city\":"}}]},"finish_reason":null}]}""",
                    """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"Shanghai\"}"}}]},"finish_reason":null}]}""",
                    """{"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":12,"completion_tokens":8,"total_tokens":20}}""",
                    "[DONE]");
            }
            return SseResponse(
                """{"choices":[{"index":0,"delta":{"reasoning":"step 1"},"finish_reason":null}]}""",
                """{"choices":[{"index":0,"delta":{"content":"连接"},"finish_reason":null}]}""",
                """{"choices":[{"index":0,"delta":{"content":"成功"},"finish_reason":null}]}""",
                """{"choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""",
                "[DONE]");
        }
        if (req.RequestUri.AbsolutePath == "/deepai_code/responses")
        {
            lastResponsesBody = await req.Content!.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(lastResponsesBody);
            Check(!string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("instructions").GetString()), "Native /responses must include non-empty instructions.");
            Check(doc.RootElement.GetProperty("store").GetBoolean() == false, "Native /responses must set store=false.");
            return SseResponse(
                """{"type":"response.created","response":{"id":"resp_astra","object":"response","status":"in_progress","model":"gpt-6.2-astra","output":[]}}""",
                """{"type":"response.output_text.delta","delta":"astra ok"}""",
                """{"type":"response.completed","response":{"id":"resp_astra","object":"response","status":"completed","model":"gpt-6.2-astra","output":[{"id":"msg_1","type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"astra ok"}]}]}}""");
        }
        return JsonResponse(HttpStatusCode.NotFound, "{}");
    });

    await using var gateway = new DeepAiGateway(settings, handler: handler, product: product, machineFingerprint: fp1);
    await gateway.StartAsync();

    // Startup must ONLY call /models (no /theos check-in, no /chat/completions)
    Check(seenPaths.SequenceEqual(["/deepai_code/models"]), "Startup must fetch models only without calling /theos or chat.");

    // On-demand BalanceAsync calls /theos
    var balance = await gateway.BalanceAsync();
    Check(balance.Balance == 123.5m && balance.Granted == 200m && balance.LaneVersion == 8 && balance.RefreshAt == "2026-12-05T01:35:13+00:00", "On-demand balance query must parse /theos fields.");

    using var local = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    // Security: missing auth -> 401, Origin header -> 403
    using (var unauth = await local.GetAsync("/v1/models"))
        Check(unauth.StatusCode == HttpStatusCode.Unauthorized, "Local API must require Bearer API Key.");
    local.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
    using (var corsReq = new HttpRequestMessage(HttpMethod.Get, "/v1/models"))
    {
        corsReq.Headers.Add("Origin", "https://evil.example");
        using var corsResp = await local.SendAsync(corsReq);
        Check(corsResp.StatusCode == HttpStatusCode.Forbidden, "Local API must block cross-origin browser requests.");
    }

    // GET /v1/models
    using (var modelsResp = await local.GetAsync("/v1/models"))
    {
        Check(modelsResp.StatusCode == HttpStatusCode.OK, "/v1/models must succeed.");
        using var doc = JsonDocument.Parse(await modelsResp.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Check(data.GetArrayLength() == 3 && data[0].GetProperty("id").GetString() == "glm-5.3-flash" && data[0].GetProperty("tier").GetString() == "免费", "/v1/models must expose free tier metadata.");
        Check(data[2].GetProperty("id").GetString() == "gpt-6.2-astra" && data[2].GetProperty("api").GetString() == "responses" && data[2].GetProperty("tier").GetString() == "40 Theos/次", "/v1/models must expose responses api and paid tier.");
    }

    // POST /v1/chat/completions (non-streaming + reasoning normalization)
    using (var chatResp = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":"hi"}],"stream":false}""", Encoding.UTF8, "application/json")))
    {
        Check(chatResp.StatusCode == HttpStatusCode.OK, "Non-streaming chat must succeed.");
        using var doc = JsonDocument.Parse(await chatResp.Content.ReadAsStringAsync());
        var msg = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
        Check(msg.GetProperty("content").GetString() == "连接成功" && msg.GetProperty("reasoning_content").GetString() == "step 1", "Chat response must normalize upstream reasoning into reasoning_content.");
    }

    // POST /v1/chat/completions (streaming + tools + include_usage)
    using (var streamResp = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":"weather?"}],"stream":true,"stream_options":{"include_usage":true},"tools":[{"type":"function","function":{"name":"get_weather","parameters":{"type":"object","properties":{"city":{"type":"string"}}}}}]}""", Encoding.UTF8, "application/json")))
    {
        Check(streamResp.StatusCode == HttpStatusCode.OK, "Streaming chat with tools must succeed.");
        string sse = await streamResp.Content.ReadAsStringAsync();
        var sseData = sse.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("data: ", StringComparison.Ordinal))
            .Select(line => line[6..].Trim())
            .ToList();
        Check(sseData.Last() == "[DONE]", "Streaming chat must end with data: [DONE].");
        string gotReasoning = "", gotToolName = "", gotToolArgs = "";
        int gotUsageTokens = 0;
        foreach (string frame in sseData.Where(d => d != "[DONE]"))
        {
            using var doc = JsonDocument.Parse(frame);
            if (doc.RootElement.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                gotUsageTokens = u.GetProperty("total_tokens").GetInt32();
            if (doc.RootElement.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0)
            {
                var delta = ch[0].GetProperty("delta");
                if (delta.TryGetProperty("reasoning_content", out var r)) gotReasoning += r.GetString();
                if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.GetArrayLength() > 0)
                {
                    var fn = tcs[0].GetProperty("function");
                    gotToolName = fn.GetProperty("name").GetString() ?? "";
                    gotToolArgs = fn.GetProperty("arguments").GetString() ?? "";
                }
            }
        }
        Check(gotReasoning == "checking weather" && gotToolName == "get_weather" && gotToolArgs == """{"city":"Shanghai"}""" && gotUsageTokens == 20, "Streaming chat must emit reasoning_content, complete tool call, usage, and [DONE].");
    }

    // Reject calling Responses-only model on /v1/chat/completions
    using (var badRoute = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"gpt-6.2-astra","messages":[{"role":"user","content":"hi"}]}""", Encoding.UTF8, "application/json")))
        Check(badRoute.StatusCode == HttpStatusCode.BadRequest, "Responses-only model on /v1/chat/completions must return 400.");

    // POST /v1/responses on chat model (bridged non-stream & stream)
    using (var bridgedResp = await local.PostAsync("/v1/responses", new StringContent("""{"model":"glm-5.3-flash","input":"hi","store":false,"stream":false}""", Encoding.UTF8, "application/json")))
    {
        Check(bridgedResp.StatusCode == HttpStatusCode.OK, "Bridged /v1/responses on chat model must succeed.");
        using var doc = JsonDocument.Parse(await bridgedResp.Content.ReadAsStringAsync());
        var output = doc.RootElement.GetProperty("output");
        Check(output[0].GetProperty("type").GetString() == "reasoning" && output[1].GetProperty("content")[0].GetProperty("text").GetString() == "连接成功", "Bridged /v1/responses must emit reasoning summary and output_text.");
    }
    using (var bridgedStream = await local.PostAsync("/v1/responses", new StringContent("""{"model":"glm-5.3-flash","input":"hi","store":false,"stream":true}""", Encoding.UTF8, "application/json")))
    {
        string body = await bridgedStream.Content.ReadAsStringAsync();
        string completedText = "";
        foreach (string line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("data: ", StringComparison.Ordinal)))
        {
            using var doc = JsonDocument.Parse(line[6..]);
            if (doc.RootElement.GetProperty("type").GetString() == "response.output_text.done")
                completedText = doc.RootElement.GetProperty("text").GetString() ?? "";
        }
        Check(bridgedStream.StatusCode == HttpStatusCode.OK && body.Contains("event: response.completed") && completedText == "连接成功", "Bridged streaming /v1/responses must emit standard SSE events.");
    }

    // POST /v1/responses on Responses-only model (native upstream /deepai_code/responses, stream & non-stream)
    using (var nativeResp = await local.PostAsync("/v1/responses", new StringContent("""{"model":"gpt-6.2-astra","input":"ping","store":false,"stream":false}""", Encoding.UTF8, "application/json")))
    {
        Check(nativeResp.StatusCode == HttpStatusCode.OK, "Native /v1/responses for openai-responses model must succeed.");
        using var doc = JsonDocument.Parse(await nativeResp.Content.ReadAsStringAsync());
        Check(doc.RootElement.GetProperty("id").GetString() == "resp_astra" && doc.RootElement.GetProperty("output")[0].GetProperty("content")[0].GetProperty("text").GetString() == "astra ok", "Native /v1/responses must forward completed response.");
    }
    using (var nativeStream = await local.PostAsync("/v1/responses", new StringContent("""{"model":"gpt-6.2-astra","input":"ping","store":false,"stream":true}""", Encoding.UTF8, "application/json")))
    {
        string body = await nativeStream.Content.ReadAsStringAsync();
        Check(nativeStream.StatusCode == HttpStatusCode.OK && body.Contains("event: response.output_text.delta") && body.Contains("astra ok"), "Native streaming /v1/responses must forward SSE frames.");
    }

    // Instance ID stays stable for the lifetime of one client/gateway
    Check(seenInstances.Count == 1, "X-DeepAI-Code-Instance must remain stable across requests in one gateway instance.");
    var stats = gateway.Status("stats");
    Check(stats.GetProperty("success_requests").GetInt32() == 6 && stats.GetProperty("failed_requests").GetInt32() == 0, "Gateway stats must accurately count successful requests.");
}

// 5. Protocol validation edge cases: reject image content, store=true, previous_response_id, non-function tools.
{
    var catalog = new DeepAiModel[] { new("glm-5.3-flash", "GLM", 320000, 131072, null, "0", true, true), new("gpt-6.2-astra", "Astra", 320000, 128000, "openai-responses", "40", true, true) };
    RejectArg(() => DeepAiProtocol.Chat(JsonDocument.Parse("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"https://example.invalid/a.png"}}]}]}""").RootElement, catalog), "Image content must be rejected.");
    RejectArg(() => DeepAiProtocol.ResponsesToChat(JsonDocument.Parse("""{"model":"glm-5.3-flash","input":"hi","store":true}""").RootElement, catalog), "store: true must be rejected.");
    RejectArg(() => DeepAiProtocol.ResponsesToChat(JsonDocument.Parse("""{"model":"glm-5.3-flash","input":"hi","previous_response_id":"resp_1"}""").RootElement, catalog), "previous_response_id must be rejected.");
    RejectArg(() => DeepAiProtocol.NativeResponses(JsonDocument.Parse("""{"model":"gpt-6.2-astra","input":"hi","tools":[{"type":"web_search"}]}""").RootElement, catalog), "Non-function tools must be rejected on native responses.");
}

// 6. Hourly quota enforcement and 401 auth invalidation state.
{
    int port = FreePort();
    var settings = new Settings
    {
        Provider = Providers.DeepAi,
        Port = port,
        HourlyQuota = 1,
        Accounts = [new Account { Provider = Providers.DeepAi, Name = "Quota", AccessToken = "fixture-deepai-key-0123456789" }]
    };
    var product = new DeepAiProduct("https://deepai-fixture.invalid");
    var handler = new StubHandler((req, _) =>
    {
        if (req.RequestUri!.AbsolutePath == "/deepai_code/models")
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"models":[{"id":"glm-5.3-flash","name":"GLM"}]}"""));
        return Task.FromResult(JsonResponse(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_api_key"}}"""));
    });
    await using var gateway = new DeepAiGateway(settings, handler: handler, product: product, machineFingerprint: fp1);
    await gateway.StartAsync();
    using var local = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    local.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
    using var first = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":"hi"}]}""", Encoding.UTF8, "application/json"));
    Check(first.StatusCode == HttpStatusCode.Unauthorized && gateway.Status("status").GetProperty("invalid").GetInt32() == 1, "401 invalid_api_key must mark gateway state as invalid.");
    using var second = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":"hi"}]}""", Encoding.UTF8, "application/json"));
    Check(second.StatusCode == HttpStatusCode.ServiceUnavailable, "Invalidated gateway must fail fast with 503 until stopped and re-authenticated.");
}

// 7. Hourly quota enforcement returns 429 after quota is reached.
{
    int port = FreePort();
    var settings = new Settings
    {
        Provider = Providers.DeepAi,
        Port = port,
        HourlyQuota = 1,
        Accounts = [new Account { Provider = Providers.DeepAi, Name = "Quota2", AccessToken = "fixture-deepai-key-0123456789" }]
    };
    var product = new DeepAiProduct("https://deepai-fixture.invalid");
    var handler = new StubHandler((req, _) =>
    {
        if (req.RequestUri!.AbsolutePath == "/deepai_code/models")
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"models":[{"id":"glm-5.3-flash","name":"GLM"}]}"""));
        return Task.FromResult(SseResponse(
            """{"choices":[{"index":0,"delta":{"content":"ok"},"finish_reason":null}]}""",
            """{"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}""",
            "[DONE]"));
    });
    await using var gateway = new DeepAiGateway(settings, handler: handler, product: product, machineFingerprint: fp1);
    await gateway.StartAsync();
    using var local = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    local.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
    using var first = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":"hi"}]}""", Encoding.UTF8, "application/json"));
    Check(first.StatusCode == HttpStatusCode.OK, "First request within hourly quota must succeed.");
    using var second = await local.PostAsync("/v1/chat/completions", new StringContent("""{"model":"glm-5.3-flash","messages":[{"role":"user","content":"hi"}]}""", Encoding.UTF8, "application/json"));
    Check(second.StatusCode == HttpStatusCode.TooManyRequests, "Second request exceeding hourly quota must return 429.");
}

Console.WriteLine($"PASS: {checks} DeepAI Code OAuth, protocol, and gateway checks (mock HTTP only; no real account or credits)");

file sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => respond(request, cancellationToken);
}
