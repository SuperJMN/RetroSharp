namespace RetroSharp.AI.Runner.Tests;

using System.Net;
using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.AI.Host.Tests;
using Xunit;

public sealed class LlmDriverProviderTests
{
    // The Ember game's tools, as its endpoint lists them.
    private static List<McpTool> CreateTools() =>
        [.. new AIToolCatalog(TestFixtures.LoadEmberManifest(), roleFilter: null, includeWaitEvent: false).Tools
            .Select(tool => new McpTool(tool.Name, tool.Description, tool.InputSchema))];

    [Fact]
    public async Task Gemini_driver_formats_request_strips_additionalProperties_and_parses_function_calls()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        {
          "candidates": [
            {
              "finishReason": "STOP",
              "content": {
                "role": "model",
                "parts": [
                  { "text": "Heading east!" },
                  {
                    "functionCall": {
                      "name": "companion_move_to",
                      "args": { "tx": 12, "delta": -1, "sprint": true, "dir": "East" }
                    }
                  },
                  {
                    "functionCall": {
                      "name": "dialogue_reply",
                      "args": { "text": "FOLLOW ME TO THE GATE!", "options": ["OK", "WAIT"] }
                    }
                  }
                ]
              }
            }
          ]
        }
        """)));

        using var http = new HttpClient(handler);
        var driver = new GeminiLlmDriver(http, apiKey: "gem-secret", model: "gemini-2.5-flash", baseUrl: "https://example.test");
        var tools = CreateTools();

        var request = new LlmRequest(
            SystemPrompt: "You are Pip.",
            Messages:
            [
                new LlmMessage(LlmMessageRole.User, Text: "Hero pressed talk."),
                new LlmMessage(LlmMessageRole.Assistant, ToolCalls: [new LlmToolCall("c1", "companion_follow", new JsonObject())]),
                new LlmMessage(LlmMessageRole.Tool, ToolResults: [new LlmToolResult("c1", "companion_follow", new JsonObject { ["status"] = "applied" }, IsError: false)]),
                new LlmMessage(LlmMessageRole.User, Text: "What next?"),
            ],
            Tools: tools,
            MaxOutputTokens: 256,
            Temperature: 0.4);

        var response = await driver.CompleteAsync(request);

        var captured = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal("https://example.test/v1beta/models/gemini-2.5-flash:generateContent", captured.RequestUri.ToString());
        Assert.Equal("gem-secret", captured.Headers["x-goog-api-key"]);

        var body = captured.JsonBody!;
        Assert.Equal("You are Pip.", body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(256, body["generationConfig"]!["maxOutputTokens"]!.GetValue<int>());
        Assert.Equal(0.4, body["generationConfig"]!["temperature"]!.GetValue<double>(), 3);

        var contents = body["contents"]!.AsArray();
        // Tool result + subsequent user message merge into one "user" content for strict role alternation.
        Assert.Equal(3, contents.Count);
        Assert.Equal("user", contents[0]!["role"]!.GetValue<string>());
        Assert.Equal("model", contents[1]!["role"]!.GetValue<string>());
        Assert.Equal("companion_follow", contents[1]!["parts"]![0]!["functionCall"]!["name"]!.GetValue<string>());
        Assert.Equal("user", contents[2]!["role"]!.GetValue<string>());
        Assert.Equal("companion_follow", contents[2]!["parts"]![0]!["functionResponse"]!["name"]!.GetValue<string>());
        Assert.Equal("What next?", contents[2]!["parts"]![1]!["text"]!.GetValue<string>());

        var declarations = body["tools"]![0]!["functionDeclarations"]!.AsArray();
        var moveDecl = declarations.Single(d => d!["name"]!.GetValue<string>() == "companion_move_to")!.AsObject();
        var moveParams = moveDecl["parameters"]!.AsObject();
        Assert.Null(moveParams["additionalProperties"]);
        Assert.Equal("object", moveParams["type"]!.GetValue<string>());
        Assert.Equal("East", moveParams["properties"]!["dir"]!["enum"]![1]!.GetValue<string>());

        Assert.Equal("Heading east!", response.Text);
        Assert.Equal("STOP", response.FinishReason);
        Assert.Equal(2, response.ToolCalls.Count);
        Assert.Equal("companion_move_to", response.ToolCalls[0].Name);
        Assert.Equal(12, response.ToolCalls[0].Arguments["tx"]!.GetValue<int>());
        Assert.Equal("dialogue_reply", response.ToolCalls[1].Name);
        Assert.Equal("FOLLOW ME TO THE GATE!", response.ToolCalls[1].Arguments["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Anthropic_driver_formats_messages_api_payload_and_parses_tool_use_blocks()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        {
          "id": "msg_1",
          "type": "message",
          "role": "assistant",
          "stop_reason": "tool_use",
          "usage": { "input_tokens": 1200, "cache_creation_input_tokens": 300, "cache_read_input_tokens": 9000, "output_tokens": 40 },
          "content": [
            { "type": "text", "text": "Watch out!" },
            {
              "type": "tool_use",
              "id": "toolu_01",
              "name": "hud_bark",
              "input": { "text": "WATCH YOUR HP!" }
            },
            {
              "type": "tool_use",
              "id": "toolu_02",
              "name": "memory_add",
              "input": { "note": "Hero took damage near NorthGate.", "tag": "combat" }
            }
          ]
        }
        """)));

        using var http = new HttpClient(handler);
        var driver = new AnthropicLlmDriver(http, apiKey: "anth-secret", model: "claude-haiku-5-5", baseUrl: "https://anthropic.test");
        var tools = CreateTools();

        var request = new LlmRequest(
            SystemPrompt: "System lore.",
            Messages:
            [
                new LlmMessage(LlmMessageRole.User, Text: "HeroHurt fired."),
                new LlmMessage(LlmMessageRole.Assistant, Text: "Checking.", ToolCalls: [new LlmToolCall("toolu_prev", "companion_follow", new JsonObject())]),
                new LlmMessage(LlmMessageRole.Tool, ToolResults: [new LlmToolResult("toolu_prev", "companion_follow", new JsonObject { ["status"] = "applied" }, IsError: true)]),
                new LlmMessage(LlmMessageRole.User, Text: "Next event."),
            ],
            Tools: tools,
            MaxOutputTokens: 320,
            Temperature: 0.2);

        var response = await driver.CompleteAsync(request);

        var captured = Assert.Single(handler.Requests);
        Assert.Equal("https://anthropic.test/v1/messages", captured.RequestUri.ToString());
        Assert.Equal("anth-secret", captured.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", captured.Headers["anthropic-version"]);

        var body = captured.JsonBody!;
        Assert.Equal("claude-haiku-5-5", body["model"]!.GetValue<string>());
        Assert.Equal(320, body["max_tokens"]!.GetValue<int>());
        // The system prompt is one text block that ends the cached prefix: the tools, then the system prompt.
        var system = Assert.Single(body["system"]!.AsArray())!;
        Assert.Equal("System lore.", system["text"]!.GetValue<string>());
        Assert.Equal("ephemeral", system["cache_control"]!["type"]!.GetValue<string>());
        Assert.Equal(0.2, body["temperature"]!.GetValue<double>(), 3);

        var messages = body["messages"]!.AsArray();
        // Tool result + subsequent user message merge into one "user" message so roles strictly alternate.
        Assert.Equal(3, messages.Count);
        Assert.Equal("tool_use", messages[1]!["content"]![1]!["type"]!.GetValue<string>());
        Assert.Equal("toolu_prev", messages[1]!["content"]![1]!["id"]!.GetValue<string>());
        Assert.Equal("tool_result", messages[2]!["content"]![0]!["type"]!.GetValue<string>());
        Assert.True(messages[2]!["content"]![0]!["is_error"]!.GetValue<bool>());
        Assert.Equal("Next event.", messages[2]!["content"]![1]!["text"]!.GetValue<string>());

        var sentTools = body["tools"]!.AsArray();
        var barkTool = sentTools.Single(t => t!["name"]!.GetValue<string>() == "hud_bark")!.AsObject();
        Assert.NotNull(barkTool["input_schema"]);
        Assert.Equal("object", barkTool["input_schema"]!["type"]!.GetValue<string>());
        Assert.All(sentTools, tool => Assert.Null(tool!["cache_control"]));

        Assert.Equal("Watch out!", response.Text);
        Assert.Equal("tool_use", response.FinishReason);
        // The call's input tokens: fresh, written to the cache and read from it.
        Assert.Equal(10_500, response.InputTokens);
        Assert.Equal(2, response.ToolCalls.Count);
        Assert.Equal("toolu_01", response.ToolCalls[0].Id);
        Assert.Equal("hud_bark", response.ToolCalls[0].Name);
        Assert.Equal("WATCH YOUR HP!", response.ToolCalls[0].Arguments["text"]!.GetValue<string>());
        Assert.Equal("memory_add", response.ToolCalls[1].Name);
    }

    [Fact]
    public async Task Anthropic_driver_without_a_system_prompt_ends_the_cached_prefix_on_its_last_tool()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{ "content": [], "stop_reason": "end_turn" }""")));
        using var http = new HttpClient(handler);
        var driver = new AnthropicLlmDriver(http, apiKey: "k", baseUrl: "https://anthropic.test");

        await driver.CompleteAsync(new LlmRequest(string.Empty, [new LlmMessage(LlmMessageRole.User, Text: "Tick.")], CreateTools(), MaxOutputTokens: 64));

        var body = Assert.Single(handler.Requests).JsonBody!;
        Assert.Null(body["system"]);
        var tools = body["tools"]!.AsArray();
        Assert.Equal("ephemeral", tools[^1]!["cache_control"]!["type"]!.GetValue<string>());
        Assert.All(tools.SkipLast(1), tool => Assert.Null(tool!["cache_control"]));
    }

    [Fact]
    public async Task OpenAI_and_Ollama_driver_formats_chat_completions_and_parses_string_and_object_arguments()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        {
          "choices": [
            {
              "finish_reason": "tool_calls",
              "message": {
                "role": "assistant",
                "content": null,
                "tool_calls": [
                  {
                    "id": "call_1",
                    "type": "function",
                    "function": {
                      "name": "dialogue_reply",
                      "arguments": "{\"text\":\"HELLO HERO!\"}"
                    }
                  },
                  {
                    "id": "call_2",
                    "type": "function",
                    "function": {
                      "name": "companion_follow",
                      "arguments": {}
                    }
                  }
                ]
              }
            }
          ]
        }
        """)));

        using var http = new HttpClient(handler);
        var tools = CreateTools();

        // OpenAI with Bearer token
        var openAi = new OpenAICompatibleLlmDriver(
            http,
            providerName: "openai",
            model: "gpt-4o-mini",
            baseUrl: "https://openai.test/v1/",
            apiKey: "sk-test");

        var request = new LlmRequest(
            SystemPrompt: "System prompt.",
            Messages:
            [
                new LlmMessage(LlmMessageRole.User, Text: "Event arrived."),
                new LlmMessage(LlmMessageRole.Assistant, ToolCalls: [new LlmToolCall("call_prev", "hud_bark", new JsonObject { ["text"] = "HI" })]),
                new LlmMessage(LlmMessageRole.Tool, ToolResults: [new LlmToolResult("call_prev", "hud_bark", new JsonObject { ["status"] = "queued" }, IsError: false)]),
            ],
            Tools: tools,
            MaxOutputTokens: 400);

        var openAiResponse = await openAi.CompleteAsync(request);

        var openAiReq = handler.Requests[0];
        Assert.Equal("https://openai.test/v1/chat/completions", openAiReq.RequestUri.ToString());
        Assert.Equal("Bearer sk-test", openAiReq.Headers["Authorization"]);
        var openAiBody = openAiReq.JsonBody!;
        Assert.Equal("gpt-4o-mini", openAiBody["model"]!.GetValue<string>());
        Assert.Equal("auto", openAiBody["tool_choice"]!.GetValue<string>());
        Assert.Equal("system", openAiBody["messages"]![0]!["role"]!.GetValue<string>());
        Assert.Equal("tool", openAiBody["messages"]![3]!["role"]!.GetValue<string>());
        Assert.Equal("call_prev", openAiBody["messages"]![3]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal("function", openAiBody["tools"]![0]!["type"]!.GetValue<string>());
        Assert.Equal(2, openAiResponse.ToolCalls.Count);
        Assert.Equal("HELLO HERO!", openAiResponse.ToolCalls[0].Arguments["text"]!.GetValue<string>());
        Assert.Equal("companion_follow", openAiResponse.ToolCalls[1].Name);

        // Ollama local endpoint without Authorization header
        var ollama = new OpenAICompatibleLlmDriver(
            http,
            providerName: "ollama",
            model: "llama3.2",
            baseUrl: "http://127.0.0.1:11434/v1",
            apiKey: null);

        await ollama.CompleteAsync(new LlmRequest("Sys", [new LlmMessage(LlmMessageRole.User, Text: "Ping")], tools, 512));

        var ollamaReq = handler.Requests[1];
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", ollamaReq.RequestUri.ToString());
        Assert.False(ollamaReq.Headers.ContainsKey("Authorization"));
        Assert.Equal("llama3.2", ollamaReq.JsonBody!["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task Drivers_classify_http_errors_timeouts_and_invalid_json_while_preserving_caller_cancellation()
    {
        var errorHandler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse("""{"error":"rate_limited"}""", HttpStatusCode.TooManyRequests)));
        using var errorHttp = new HttpClient(errorHandler);
        var gemini = new GeminiLlmDriver(errorHttp, apiKey: "k");

        var httpEx = await Assert.ThrowsAsync<LlmDriverException>(() =>
            gemini.CompleteAsync(new LlmRequest("s", [new LlmMessage(LlmMessageRole.User, Text: "hi")], [], 512)));
        Assert.Equal(LlmFailureKind.HttpError, httpEx.FailureKind);
        Assert.Equal(429, httpEx.StatusCode);

        // Timeout: HttpClient throws TaskCanceledException when caller token is NOT cancelled
        var timeoutHandler = new StubHttpMessageHandler((_, _, _) => throw new TaskCanceledException("HTTP timeout"));
        using var timeoutHttp = new HttpClient(timeoutHandler);
        var anthropic = new AnthropicLlmDriver(timeoutHttp, apiKey: "k");

        var timeoutEx = await Assert.ThrowsAsync<LlmDriverException>(() =>
            anthropic.CompleteAsync(new LlmRequest("s", [new LlmMessage(LlmMessageRole.User, Text: "hi")], [], 512)));
        Assert.Equal(LlmFailureKind.Timeout, timeoutEx.FailureKind);

        // Caller cancellation propagates OperationCanceledException
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelHandler = new StubHttpMessageHandler((_, _, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(StubHttpMessageHandler.JsonResponse("{}"));
        });
        using var cancelHttp = new HttpClient(cancelHandler);
        var openAi = new OpenAICompatibleLlmDriver(cancelHttp, "openai", "gpt-4o-mini", OpenAICompatibleLlmDriver.DefaultOpenAIBaseUrl, "k");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            openAi.CompleteAsync(new LlmRequest("s", [new LlmMessage(LlmMessageRole.User, Text: "hi")], [], 512), cts.Token));

        // Malformed JSON raises InvalidResponse
        var badJsonHandler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse("not-json")));
        using var badHttp = new HttpClient(badJsonHandler);
        var badDriver = new OpenAICompatibleLlmDriver(badHttp, "ollama", "llama3.2", OpenAICompatibleLlmDriver.DefaultOllamaBaseUrl);
        var badEx = await Assert.ThrowsAsync<LlmDriverException>(() =>
            badDriver.CompleteAsync(new LlmRequest("s", [new LlmMessage(LlmMessageRole.User, Text: "hi")], [], 512)));
        Assert.Equal(LlmFailureKind.InvalidResponse, badEx.FailureKind);
    }

    [Fact]
    public async Task Driver_factory_resolves_defaults_env_vars_never_leaks_openai_key_to_ollama_and_rejects_missing_required_keys()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        {
          "choices": [
            { "finish_reason": "stop", "message": { "role": "assistant", "content": "ok" } }
          ]
        }
        """)));
        using var http = new HttpClient(handler);

        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GEMINI_API_KEY"] = "gem-env",
            ["ANTHROPIC_API_KEY"] = "anth-env",
            ["OPENAI_API_KEY"] = "openai-env",
        };
        string? ReadEnv(string name) => env.TryGetValue(name, out var val) ? val : null;

        var gemOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "gemini"]).Options!;
        var gemDriver = LlmDriverFactory.Create(gemOpts, http, ReadEnv);
        Assert.Equal("gemini", gemDriver.ProviderName);
        Assert.Equal(GeminiLlmDriver.DefaultModel, gemDriver.Model);

        // The documented default is a current model: a retired one fails every call into the fallback line (#4410).
        var anthDefaultOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "anthropic"]).Options!;
        var anthDefaultDriver = LlmDriverFactory.Create(anthDefaultOpts, http, ReadEnv);
        Assert.Equal("anthropic", anthDefaultDriver.ProviderName);
        Assert.Equal("claude-sonnet-5-5", anthDefaultDriver.Model);

        var anthOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "anthropic", "--model", "claude-haiku-5-5"]).Options!;
        var anthDriver = LlmDriverFactory.Create(anthOpts, http, ReadEnv);
        Assert.Equal("claude-haiku-5-5", anthDriver.Model);

        var openAiOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "openai"]).Options!;
        var openAiDriver = LlmDriverFactory.Create(openAiOpts, http, ReadEnv);
        Assert.Equal("openai", openAiDriver.ProviderName);
        Assert.Equal(OpenAICompatibleLlmDriver.DefaultOpenAIModel, openAiDriver.Model);

        // Ollama must NOT send OPENAI_API_KEY from the environment to a custom --base-url
        var ollamaOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "ollama", "--base-url", "https://remote-ollama.test/v1"]).Options!;
        var ollamaDriver = LlmDriverFactory.Create(ollamaOpts, http, ReadEnv);
        Assert.Equal("ollama", ollamaDriver.ProviderName);
        Assert.Equal(OpenAICompatibleLlmDriver.DefaultOllamaModel, ollamaDriver.Model);
        await ollamaDriver.CompleteAsync(new LlmRequest("Sys", [new LlmMessage(LlmMessageRole.User, Text: "Ping")], [], 512));
        Assert.False(handler.Requests[^1].Headers.ContainsKey("Authorization"));

        // Explicit --api-key on Ollama IS sent when requested
        var ollamaKeyOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "ollama", "--api-key", "ollama-token"]).Options!;
        var ollamaKeyDriver = LlmDriverFactory.Create(ollamaKeyOpts, http, ReadEnv);
        await ollamaKeyDriver.CompleteAsync(new LlmRequest("Sys", [new LlmMessage(LlmMessageRole.User, Text: "Ping")], [], 512));
        Assert.Equal("Bearer ollama-token", handler.Requests[^1].Headers["Authorization"]);

        // Custom OpenAI-compatible base URL (e.g. local vLLM / LM Studio) needs no API key
        var localOpenAiOpts = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "openai", "--base-url", "http://127.0.0.1:8000/v1"]).Options!;
        var localOpenAiDriver = LlmDriverFactory.Create(localOpenAiOpts, http, _ => null);
        Assert.Equal("openai", localOpenAiDriver.ProviderName);

        // Default cloud endpoints reject missing API keys
        Assert.Throws<RunnerConfigurationException>(() => LlmDriverFactory.Create(gemOpts, http, _ => null));
        Assert.Throws<RunnerConfigurationException>(() => LlmDriverFactory.Create(anthOpts, http, _ => null));
        Assert.Throws<RunnerConfigurationException>(() => LlmDriverFactory.Create(openAiOpts, http, _ => null));

        // #4432: the subscription providers run the player's CLI, which takes no key, URL or temperature: the runner
        // refuses to start with one rather than ignore it.
        static RunnerCliOptions Cli(params string[] extra) =>
            RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", .. extra]).Options!;
        var claudeCode = LlmDriverFactory.Create(Cli("--provider", "claude-code"), http, ReadEnv);
        Assert.Equal(("claude-code", "sonnet"), (claudeCode.ProviderName, claudeCode.Model));
        Assert.Equal("haiku", LlmDriverFactory.Create(Cli("--provider", "claude-code", "--model", "haiku"), http, ReadEnv).Model);
        var codex = LlmDriverFactory.Create(Cli("--provider", "codex"), http, ReadEnv);
        Assert.Equal(("codex", "default"), (codex.ProviderName, codex.Model));
        foreach (var provider in (string[])["claude-code", "codex"])
        {
            foreach (string[] extra in (string[][])[["--api-key", "k"], ["--base-url", "http://127.0.0.1:1/v1"], ["--temperature", "0.5"]])
            {
                var refused = Assert.Throws<RunnerConfigurationException>(() => LlmDriverFactory.Create(Cli(["--provider", provider, .. extra]), http, ReadEnv));
                Assert.Contains(extra[0], refused.Message, StringComparison.Ordinal);
            }
        }
    }

    // #4461: the PNG a look returned, as the endpoint sent it, and the request whose last message holds its result.
    internal static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 1, 2, 3, 254, 255];

    internal static readonly JsonObject Caption = new() { ["hero"] = new JsonObject { ["x"] = 216, ["y"] = 192, ["facing"] = "Up" }, ["ahead"] = new JsonObject { ["classes"] = new JsonArray("tree") } };

    internal static LlmRequest LookRequest() =>
        new(
            "Sys",
            [
                new LlmMessage(LlmMessageRole.User, Text: "The player says: WHAT IS THIS IN FRONT OF ME?"),
                new LlmMessage(LlmMessageRole.Assistant, ToolCalls: [new LlmToolCall("call_look", "look", [])]),
                new LlmMessage(LlmMessageRole.Tool, ToolResults: [new LlmToolResult("call_look", "look", Caption.DeepClone().AsObject(), IsError: false) { Pictures = [new LlmPicture("image/png", Png)] }]),
            ],
            CreateTools(),
            MaxOutputTokens: 256);

    // #4462: a talk's wake, whose view's picture comes with the user message.
    internal const string Wake = """{"reason":"dialogue","view":{"picture":"around"}}""";

    internal static LlmRequest WakeRequest() =>
        new("Sys", [new LlmMessage(LlmMessageRole.User, Text: Wake) { Pictures = [new LlmPicture("image/png", Png)] }], CreateTools(), MaxOutputTokens: 256);

    // #4462: the Messages API takes a wake's picture as an image block after the wake's text in the user message.
    [Fact]
    public async Task Anthropic_driver_puts_a_wakes_picture_after_its_text_in_the_user_message_byte_for_byte()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{ "content": [], "stop_reason": "end_turn" }""")));
        using var http = new HttpClient(handler);

        await new AnthropicLlmDriver(http, apiKey: "k", baseUrl: "https://anthropic.test").CompleteAsync(WakeRequest());

        var message = Assert.Single(Assert.Single(handler.Requests).JsonBody!["messages"]!.AsArray())!;
        Assert.Equal("user", message["role"]!.GetValue<string>());
        var blocks = message["content"]!.AsArray();
        Assert.Equal(["text", "image"], blocks.Select(block => block!["type"]!.GetValue<string>()));
        Assert.Equal(Wake, blocks[0]!["text"]!.GetValue<string>());
        Assert.Equal(("base64", "image/png"), (blocks[1]!["source"]!["type"]!.GetValue<string>(), blocks[1]!["source"]!["media_type"]!.GetValue<string>()));
        Assert.Equal(Png, Convert.FromBase64String(blocks[1]!["source"]!["data"]!.GetValue<string>()));
    }

    // #4462: chat completions take a wake's picture as an image_url part after the text part of the user message's content.
    [Theory]
    [InlineData("openai")]
    [InlineData("ollama")]
    public async Task OpenAI_compatible_driver_puts_a_wakes_picture_after_its_text_in_the_user_message_byte_for_byte(string provider)
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        { "choices": [ { "finish_reason": "stop", "message": { "role": "assistant", "content": "A tree." } } ] }
        """)));
        using var http = new HttpClient(handler);

        await new OpenAICompatibleLlmDriver(http, provider, "a-vision-model", "https://compatible.test/v1").CompleteAsync(WakeRequest());

        var messages = Assert.Single(handler.Requests).JsonBody!["messages"]!.AsArray();
        Assert.Equal(["system", "user"], messages.Select(message => message!["role"]!.GetValue<string>()));
        var parts = messages[1]!["content"]!.AsArray();
        Assert.Equal(["text", "image_url"], parts.Select(part => part!["type"]!.GetValue<string>()));
        Assert.Equal(Wake, parts[0]!["text"]!.GetValue<string>());
        var url = parts[1]!["image_url"]!["url"]!.GetValue<string>();
        Assert.StartsWith("data:image/png;base64,", url, StringComparison.Ordinal);
        Assert.Equal(Png, Convert.FromBase64String(url["data:image/png;base64,".Length..]));
    }

    // #4462: Gemini takes a wake's picture as an inlineData part after the text part of the user content.
    [Fact]
    public async Task Gemini_driver_puts_a_wakes_picture_after_its_text_in_the_user_content_byte_for_byte()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        { "candidates": [ { "finishReason": "STOP", "content": { "role": "model", "parts": [ { "text": "A tree." } ] } } ] }
        """)));
        using var http = new HttpClient(handler);

        await new GeminiLlmDriver(http, apiKey: "k", baseUrl: "https://gemini.test").CompleteAsync(WakeRequest());

        var content = Assert.Single(Assert.Single(handler.Requests).JsonBody!["contents"]!.AsArray())!;
        Assert.Equal("user", content["role"]!.GetValue<string>());
        var parts = content["parts"]!.AsArray();
        Assert.Equal(Wake, parts[0]!["text"]!.GetValue<string>());
        Assert.Equal("image/png", parts[1]!["inlineData"]!["mimeType"]!.GetValue<string>());
        Assert.Equal(Png, Convert.FromBase64String(parts[1]!["inlineData"]!["data"]!.GetValue<string>()));
    }

    // #4461: the Messages API takes a picture as an image block inside the tool_result, beside the caption's text.
    [Fact]
    public async Task Anthropic_driver_puts_a_looks_picture_in_its_tool_result_byte_for_byte()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""{ "content": [], "stop_reason": "end_turn" }""")));
        using var http = new HttpClient(handler);

        await new AnthropicLlmDriver(http, apiKey: "k", baseUrl: "https://anthropic.test").CompleteAsync(LookRequest());

        var result = Assert.Single(handler.Requests).JsonBody!["messages"]![2]!["content"]![0]!;
        Assert.Equal(("tool_result", "call_look"), (result["type"]!.GetValue<string>(), result["tool_use_id"]!.GetValue<string>()));
        var blocks = result["content"]!.AsArray();
        Assert.Equal(["image", "text"], blocks.Select(block => block!["type"]!.GetValue<string>()));
        Assert.Equal(("base64", "image/png"), (blocks[0]!["source"]!["type"]!.GetValue<string>(), blocks[0]!["source"]!["media_type"]!.GetValue<string>()));
        Assert.Equal(Png, Convert.FromBase64String(blocks[0]!["source"]!["data"]!.GetValue<string>()));
        Assert.Equal(Caption.ToJsonString(), blocks[1]!["text"]!.GetValue<string>());
    }

    // #4461: a chat completions tool message takes text: the caption goes there, and the picture in the user message right
    // after it, which names the call it came from. Ollama speaks the same API.
    [Theory]
    [InlineData("openai")]
    [InlineData("ollama")]
    public async Task OpenAI_compatible_driver_puts_a_looks_picture_in_a_user_message_after_its_tool_message_byte_for_byte(string provider)
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        { "choices": [ { "finish_reason": "stop", "message": { "role": "assistant", "content": "A tree." } } ] }
        """)));
        using var http = new HttpClient(handler);

        await new OpenAICompatibleLlmDriver(http, provider, "a-vision-model", "https://compatible.test/v1").CompleteAsync(LookRequest());

        var messages = Assert.Single(handler.Requests).JsonBody!["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "tool", "user"], messages.Select(message => message!["role"]!.GetValue<string>()));
        Assert.Equal(Caption.ToJsonString(), messages[3]!["content"]!.GetValue<string>());
        var parts = messages[4]!["content"]!.AsArray();
        Assert.Equal(["text", "image_url"], parts.Select(part => part!["type"]!.GetValue<string>()));
        Assert.Contains("look (call_look)", parts[0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        var url = parts[1]!["image_url"]!["url"]!.GetValue<string>();
        Assert.StartsWith("data:image/png;base64,", url, StringComparison.Ordinal);
        Assert.Equal(Png, Convert.FromBase64String(url["data:image/png;base64,".Length..]));
    }

    // #4461: a Gemini functionResponse takes JSON: the picture follows it in the same user content, as inline data, after a
    // text part that names the call.
    [Fact]
    public async Task Gemini_driver_puts_a_looks_picture_after_its_function_response_byte_for_byte()
    {
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse("""
        { "candidates": [ { "finishReason": "STOP", "content": { "role": "model", "parts": [ { "text": "A tree." } ] } } ] }
        """)));
        using var http = new HttpClient(handler);

        await new GeminiLlmDriver(http, apiKey: "k", baseUrl: "https://gemini.test").CompleteAsync(LookRequest());

        var contents = Assert.Single(handler.Requests).JsonBody!["contents"]!.AsArray();
        Assert.Equal(["user", "model", "user"], contents.Select(content => content!["role"]!.GetValue<string>()));
        var parts = contents[2]!["parts"]!.AsArray();
        Assert.Equal(Caption.ToJsonString(), parts[0]!["functionResponse"]!["response"]!.ToJsonString());
        Assert.Contains("look (call_look)", parts[1]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("image/png", parts[2]!["inlineData"]!["mimeType"]!.GetValue<string>());
        Assert.Equal(Png, Convert.FromBase64String(parts[2]!["inlineData"]!["data"]!.GetValue<string>()));
    }

    // #4461: whether a model takes pictures is the provider's (Ollama's default model has none) or --pictures', which
    // overrides it either way; a model's name says nothing.
    [Theory]
    [InlineData("anthropic", null, true)]
    [InlineData("openai", null, true)]
    [InlineData("gemini", null, true)]
    [InlineData("claude-code", null, true)]
    [InlineData("codex", null, true)]
    [InlineData("ollama", null, false)]
    [InlineData("ollama", "on", true)]
    [InlineData("anthropic", "off", false)]
    [InlineData("codex", "off", false)]
    public void Driver_factory_sets_whether_the_model_sees_pictures_from_the_provider_and_the_pictures_option(string provider, string? pictures, bool sees)
    {
        using var http = new HttpClient();
        string[] option = pictures is null ? [] : ["--pictures", pictures];
        var options = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", provider, .. option]).Options!;

        Assert.Equal(sees, LlmDriverFactory.Create(options, http, _ => "key").SeesPictures);
    }

    [Fact]
    public void The_pictures_option_takes_on_or_off()
    {
        var parsed = RunnerCliParser.Parse(["--mcp", "http://127.0.0.1:8080/consoles/pc/mcp", "--provider", "ollama", "--pictures", "yes"]);

        Assert.Equal("Invalid --pictures 'yes'. Expected on or off.", parsed.Error);
    }
}
