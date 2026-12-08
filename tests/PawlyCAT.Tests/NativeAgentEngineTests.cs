using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Tests;

public sealed class NativeAgentEngineTests
{
    private static readonly AgentLlmOptions TestOptions = new("https://example.invalid", "test-key", "test-model");
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    private static AgentToolDefinition MakeTool(
        string name,
        CommandPermission permission,
        AgentToolRiskLevel riskLevel,
        bool allowExternalMcp = true)
    {
        return new AgentToolDefinition(
            name,
            name,
            permission,
            riskLevel,
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
            allowExternalMcp);
    }

    [Fact]
    public async Task PermissionGate_AllowsReadsAcrossAllLevels()
    {
        var gate = new AgentPermissionGate();
        var readTool = MakeTool("project.list", CommandPermission.Read, AgentToolRiskLevel.Read);

        foreach (AgentAuthorizationLevel level in Enum.GetValues<AgentAuthorizationLevel>())
        {
            var promptCalled = false;
            var decision = await gate.EvaluateAsync(
                readTool,
                "{}",
                AgentCallerScope.BuiltInGlobal,
                level,
                externalMcpMaxLevel: null,
                (_, _) => { promptCalled = true; return Task.FromResult(false); });

            Assert.True(decision.Allowed);
            Assert.False(promptCalled);
        }
    }

    [Fact]
    public async Task PermissionGate_DenyAll_BlocksWritesWithoutPrompt()
    {
        var gate = new AgentPermissionGate();
        var low = MakeTool("segment.update", CommandPermission.Write, AgentToolRiskLevel.LowRiskWrite);
        var high = MakeTool("project.delete", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite);

        var promptCalled = false;
        var lowDecision = await gate.EvaluateAsync(
            low, "{}", AgentCallerScope.BuiltInWorkspace, AgentAuthorizationLevel.DenyAll, null,
            (_, _) => { promptCalled = true; return Task.FromResult(true); });
        var highDecision = await gate.EvaluateAsync(
            high, "{}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.DenyAll, null,
            (_, _) => { promptCalled = true; return Task.FromResult(true); });

        Assert.False(lowDecision.Allowed);
        Assert.False(highDecision.Allowed);
        Assert.False(promptCalled);
    }

    [Fact]
    public async Task PermissionGate_ManualApproval_RequiresHandlerAndFailsClosed()
    {
        var gate = new AgentPermissionGate();
        var low = MakeTool("segment.update", CommandPermission.Write, AgentToolRiskLevel.LowRiskWrite);

        var noHost = await gate.EvaluateAsync(
            low, "{\"id\":\"1\"}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.ManualApproval, null, null);
        Assert.False(noHost.Allowed);
        Assert.True(noHost.RequiredManualApproval);

        var throwingHost = await gate.EvaluateAsync(
            low, "{\"id\":\"1\"}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.ManualApproval, null,
            (_, _) => throw new InvalidOperationException("boom"));
        Assert.False(throwingHost.Allowed);

        var deniedHost = await gate.EvaluateAsync(
            low, "{\"id\":\"1\"}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.ManualApproval, null,
            (_, _) => Task.FromResult(false));
        Assert.False(deniedHost.Allowed);

        AgentApprovalContext? captured = null;
        var approvedHost = await gate.EvaluateAsync(
            low, "{\"id\":\"1\"}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.ManualApproval, null,
            (ctx, _) => { captured = ctx; return Task.FromResult(true); });
        Assert.True(approvedHost.Allowed);
        Assert.NotNull(captured);
        Assert.Equal("segment.update", captured!.ToolName);
        Assert.Contains("\n", captured.FormattedInputJson);
    }

    [Fact]
    public async Task PermissionGate_SmartApproval_GradesLowVsHighRisk()
    {
        var gate = new AgentPermissionGate();

        Assert.Equal(AgentToolRiskLevel.LowRiskWrite, AgentPermissionGate.ClassifyCommandRisk("segment.update", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.LowRiskWrite, AgentPermissionGate.ClassifyCommandRisk("project.create", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.LowRiskWrite, AgentPermissionGate.ClassifyCommandRisk("tm.upsert", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.LowRiskWrite, AgentPermissionGate.ClassifyCommandRisk("tb.upsert", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.HighRiskWrite, AgentPermissionGate.ClassifyCommandRisk("project.delete", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.HighRiskWrite, AgentPermissionGate.ClassifyCommandRisk("document.export", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.HighRiskWrite, AgentPermissionGate.ClassifyCommandRisk("project.settings.update", CommandPermission.Write));
        Assert.Equal(AgentToolRiskLevel.HighRiskWrite, AgentPermissionGate.ClassifyCommandRisk("unknown.write", CommandPermission.Write));

        var lowPromptCount = 0;
        var lowTool = MakeTool("tm.upsert", CommandPermission.Write, AgentToolRiskLevel.LowRiskWrite);
        var lowDecision = await gate.EvaluateAsync(
            lowTool, "{}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.SmartApproval, null,
            (_, _) => { lowPromptCount++; return Task.FromResult(false); });
        Assert.True(lowDecision.Allowed);
        Assert.Equal(0, lowPromptCount);

        var highPromptCount = 0;
        var highTool = MakeTool("project.delete", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite);
        var highDenied = await gate.EvaluateAsync(
            highTool, "{}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.SmartApproval, null,
            (_, _) => { highPromptCount++; return Task.FromResult(false); });
        Assert.False(highDenied.Allowed);
        Assert.Equal(1, highPromptCount);
    }

    [Fact]
    public async Task PermissionGate_FullAccess_AndExternalMcpCeiling()
    {
        var gate = new AgentPermissionGate();
        var high = MakeTool("project.delete", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite, allowExternalMcp: true);
        var builtInOnly = MakeTool("agent.secrets", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite, allowExternalMcp: false);

        var fullDecision = await gate.EvaluateAsync(
            high, "{}", AgentCallerScope.BuiltInGlobal, AgentAuthorizationLevel.FullAccess, null, null);
        Assert.True(fullDecision.Allowed);

        var blockedExternal = await gate.EvaluateAsync(
            builtInOnly, "{}", AgentCallerScope.ExternalMcp, AgentAuthorizationLevel.FullAccess, AgentAuthorizationLevel.FullAccess, null);
        Assert.False(blockedExternal.Allowed);

        // External MCP requested FullAccess, but BuiltIn is ManualApproval -> capped at ManualApproval (must not escalate!).
        var promptCount = 0;
        var cappedExternal = await gate.EvaluateAsync(
            high, "{}", AgentCallerScope.ExternalMcp, AgentAuthorizationLevel.ManualApproval, AgentAuthorizationLevel.FullAccess,
            (_, _) => { promptCount++; return Task.FromResult(false); });
        Assert.False(cappedExternal.Allowed);
        Assert.Equal(1, promptCount);
    }

    [Fact]
    public async Task ToolGateway_ExportsNormalizedSchemas_AndExecutesLiveCommands()
    {
        var temp = CreateTempDir();
        try
        {
            var runtime = new PawlyCATRuntime(Path.Combine(temp, "main.db"));
            var gateway = new AgentToolGateway(runtime.Commands);
            var tools = gateway.GetTools(AgentCallerScope.BuiltInGlobal);

            Assert.True(tools.Count >= 35);
            foreach (var tool in tools)
            {
                var wireName = AgentToolGateway.ToWireToolName(tool.Name);
                Assert.DoesNotContain(".", wireName);
                Assert.Equal(tool.Name, gateway.ResolveCanonicalToolName(wireName));
                Assert.Equal(tool.Name, gateway.ResolveCanonicalToolName(tool.Name));

                var schemaObj = Assert.IsType<JsonObject>(tool.InputSchema);
                Assert.Equal("object", schemaObj["type"]?.ToString());
                Assert.IsType<JsonObject>(schemaObj["properties"]);
                Assert.False(schemaObj.ContainsKey("$schema"));
            }

            var createResult = await gateway.ExecuteToolAsync(
                "project__create",
                "{\"name\":\"Demo\",\"sourceLang\":\"en\",\"targetLang\":\"zh\"}",
                AgentCallerScope.BuiltInGlobal,
                AgentAuthorizationLevel.SmartApproval);

            Assert.True(createResult.Success);
            Assert.NotNull(createResult.Data);
            Assert.Equal("Demo", createResult.Data!.Value.GetProperty("name").GetString());

            var listResult = await gateway.ExecuteToolAsync(
                "project__list",
                "{}",
                AgentCallerScope.BuiltInGlobal,
                AgentAuthorizationLevel.DenyAll);

            Assert.True(listResult.Success);
            Assert.Single(listResult.Data!.Value.EnumerateArray());
        }
        finally
        {
            CleanupTempDir(temp);
        }
    }

    [Fact]
    public async Task OpenAiLlmClient_StreamsSseDeltas_AssemblesToolCalls_RetriesReasoning_AndRedactsSecrets()
    {
        var ssePayload = string.Join("\n",
        [
            "data: {\"choices\":[{\"delta\":{\"content\":\"Hello \"}}]}",
            "",
            "data: {\"choices\":[{\"delta\":{\"content\":\"world\"}}]}",
            "",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"project__list\",\"arguments\":\"{\"}}]}}]}",
            "",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"}\"}}]}}]}",
            "",
            "data: [DONE]",
            ""
        ]);

        var requestBodies = new List<string>();
        var callCount = 0;
        var handler = new StubHttpMessageHandler(async req =>
        {
            callCount++;
            var body = await req.Content!.ReadAsStringAsync();
            requestBodies.Add(body);

            if (callCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"Unsupported parameter: reasoning_effort\"}}", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        using var httpClient = new HttpClient(handler);
        var client = new OpenAiCompatibleLlmClient(httpClient);
        var deltas = new List<string>();

        var result = await client.StreamCompletionAsync(
            new AgentLlmOptions("https://example.invalid", "sk-secret-value-12345", "gpt-test", "high"),
            [new AgentMessage("user", "hi")],
            [],
            delta => deltas.Add(delta));

        Assert.Equal(2, callCount);
        Assert.Contains("\"reasoning_effort\":\"high\"", requestBodies[0]);
        Assert.DoesNotContain("reasoning_effort", requestBodies[1]);
        Assert.Equal(["Hello ", "world"], deltas);
        Assert.Equal("Hello world", result.Content);
        var tc = Assert.Single(result.ToolCalls);
        Assert.Equal("call_1", tc.Id);
        Assert.Equal("project__list", tc.Name);
        Assert.Equal("{}", tc.ArgumentsJson);

        // Verify secret redaction on error responses.
        var secretHandler = new StubHttpMessageHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("{\"error\":{\"message\":\"Bad key sk-secret-value-12345 with Bearer my-token\"}}", Encoding.UTF8, "application/json")
        }));
        using var errHttp = new HttpClient(secretHandler);
        var errClient = new OpenAiCompatibleLlmClient(errHttp);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            errClient.StreamCompletionAsync(
                new AgentLlmOptions("https://example.invalid", "sk-secret-value-12345", "gpt-test"),
                [new AgentMessage("user", "hi")],
                [],
                null));

        Assert.DoesNotContain("sk-secret-value-12345", ex.Message);
        Assert.DoesNotContain("my-token", ex.Message);
        Assert.Contains("[REDACTED]", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("42")]
    [InlineData("\"{}\"")]
    [InlineData("\u00a0{}")]
    public async Task ToolGateway_RejectsNonObjectArgumentsBeforeApproval(string? arguments)
    {
        var tool = MakeTool("test.write", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite);
        var provider = new RecordingToolProvider(tool);
        var gate = new AgentPermissionGate();
        var gateway = new AgentToolGateway(new CommandRegistry(), [provider], gate);
        var approvalCount = 0;
        Task<bool> Approve(AgentApprovalContext _, CancellationToken __)
        {
            approvalCount++;
            return Task.FromResult(true);
        }

        var result = await gateway.ExecuteToolAsync("test__write", arguments, AgentCallerScope.BuiltInGlobal,
            AgentAuthorizationLevel.ManualApproval, manualApprovalHandler: Approve);
        var directDecision = await gate.EvaluateAsync(tool, arguments!, AgentCallerScope.BuiltInGlobal,
            AgentAuthorizationLevel.ManualApproval, null, Approve);

        Assert.False(result.Success);
        Assert.Equal("validation_error", result.Error?.Code);
        Assert.Equal("validation_error", directDecision.DenialCode);
        Assert.Equal(0, approvalCount);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public async Task ToolGateway_ExternalMcpFiltersToolsAndEnforcesBothSidesOfPrivilegeCeiling()
    {
        var builtInOnly = MakeTool("test.internal", CommandPermission.Read, AgentToolRiskLevel.Read, allowExternalMcp: false);
        var shared = MakeTool("test.shared", CommandPermission.Write, AgentToolRiskLevel.LowRiskWrite);
        var provider = new RecordingToolProvider(builtInOnly, shared);
        var gateway = new AgentToolGateway(new CommandRegistry(), [provider]);
        var approvalCount = 0;
        Task<bool> Approve(AgentApprovalContext context, CancellationToken _)
        {
            Assert.Equal(shared.Name, context.ToolName);
            Assert.Equal(AgentCallerScope.ExternalMcp, context.CallerScope);
            approvalCount++;
            return Task.FromResult(true);
        }

        const AgentCallerScope external = AgentCallerScope.ExternalMcp;
        const AgentAuthorizationLevel manual = AgentAuthorizationLevel.ManualApproval;
        const AgentAuthorizationLevel full = AgentAuthorizationLevel.FullAccess;
        Assert.Contains(builtInOnly.Name, gateway.GetTools(AgentCallerScope.BuiltInGlobal).Select(tool => tool.Name));
        Assert.Equal(shared.Name, Assert.Single(gateway.GetTools(external)).Name);

        var excluded = await gateway.ExecuteToolAsync("test__internal", "{}", external, full, full, Approve);
        var denied = await gateway.ExecuteToolAsync(shared.Name, "{}", external, full, AgentAuthorizationLevel.DenyAll, Approve);
        Assert.Equal("permission_denied", excluded.Error?.Code);
        Assert.Equal("permission_denied", denied.Error?.Code);
        Assert.Equal(0, approvalCount);
        Assert.Empty(provider.Calls);

        Assert.True((await gateway.ExecuteToolAsync(shared.Name, "{}", external, full, manual, Approve)).Success);
        Assert.True((await gateway.ExecuteToolAsync(shared.Name, "{}", external, manual, full, Approve)).Success);
        Assert.Equal(2, approvalCount);
        Assert.Equal([(shared.Name, "{}"), (shared.Name, "{}")], provider.Calls);
    }

    [Theory]
    [InlineData("test.read", "test__read")]
    [InlineData("test._read", "test_.read")]
    public void ToolGateway_RejectsWireCollisions(string first, string second)
    {
        var provider = new RecordingToolProvider(
            MakeTool(first, CommandPermission.Read, AgentToolRiskLevel.Read),
            MakeTool(second, CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite, allowExternalMcp: false));

        var error = Assert.Throws<InvalidOperationException>(() => new AgentToolGateway(new CommandRegistry(), [provider]));

        Assert.Contains("share wire name", error.Message);
        Assert.Contains(AgentToolGateway.ToWireToolName(first), error.Message);
    }

    [Fact]
    public void ToolGateway_UsesExactWireNamesAndPreservesNestedAndCompositeSchemaConstraints()
    {
        var tool = MakeTool("test.__read", CommandPermission.Read, AgentToolRiskLevel.Read);
        var gateway = new AgentToolGateway(new CommandRegistry(), [new RecordingToolProvider(tool)]);
        Assert.Equal(tool.Name, gateway.ResolveCanonicalToolName("test____read"));
        Assert.Null(gateway.ResolveCanonicalToolName("test..read"));

        var source = JsonNode.Parse("""
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": ["object", "null"],
              "anyOf": [
                {"properties": {"value": {"type": ["string", "null"]}}},
                {"required": ["other"]}
              ]
            }
            """)!;
        var schema = Assert.IsType<JsonObject>(AgentToolGateway.NormalizeParametersSchema(source));
        Assert.Equal("object", schema["type"]!.GetValue<string>());
        Assert.Empty(Assert.IsType<JsonObject>(schema["properties"]));
        Assert.True(JsonNode.DeepEquals(source["anyOf"], schema["anyOf"]));
        Assert.IsType<JsonArray>(source["type"]);
        Assert.NotNull(source["$schema"]);
        Assert.Null(schema["$schema"]);
        Assert.NotSame(source["anyOf"], schema["anyOf"]);
        Assert.Empty(Assert.IsType<JsonObject>(AgentToolGateway.NormalizeParametersSchema(
            JsonNode.Parse("""{"properties":null}"""))["properties"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenAiLlmClient_ParsesMultilineEventsAndInterleavedIndexedToolCalls(bool includeDone)
    {
        const string sse = """
            : keepalive
            event: message
            data: {"choices":[
            data: {"delta":{"content":"Working","tool_calls":[{"index":1,"id":"second","function":{"name":"test__write","arguments":"["}},{"index":0,"id":"first","function":{"name":"test__","arguments":"{"}}]}}]}

            id: 2
            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"read","arguments":"}"}},{"index":1,"function":{"arguments":"]"}}]}}]}

            data: {"choices":[{"delta":{},"finish_reason":"tool_calls"}]}

            data: {"choices":[]}

            data: [DONE]

            """;
        using var httpClient = CreateHttpClient(
            includeDone ? sse : sse[..sse.IndexOf("data: [DONE]", StringComparison.Ordinal)], "text/event-stream");
        var deltas = new List<string>();

        var completion = await new OpenAiCompatibleLlmClient(httpClient)
            .StreamCompletionAsync(TestOptions, [], [], deltas.Add);

        Assert.Equal(["Working"], deltas);
        Assert.Equal("Working", completion.Content);
        Assert.Equal(
            [new AgentToolCall("first", "test__read", "{}"), new AgentToolCall("second", "test__write", "[]")],
            completion.ToolCalls);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("application/vnd.test+json")]
    [InlineData("text/event-stream")]
    [InlineData("text/plain")]
    public async Task OpenAiLlmClient_ParsesFullJsonAndPreservesMalformedArgumentStrings(string mediaType)
    {
        const string json = """
            {
              "choices": [{"message": {"content": "A response", "tool_calls": [
                {"id": "missing", "function": {"name": "test__write"}},
                {"id": "empty", "function": {"name": "test__write", "arguments": ""}},
                {"id": "broken", "function": {"name": "test__write", "arguments": "{"}}
              ]}}]
            }
            """;
        using var httpClient = CreateHttpClient(json, mediaType);
        var deltas = new List<string>();

        var completion = await new OpenAiCompatibleLlmClient(httpClient)
            .StreamCompletionAsync(TestOptions, [], [], deltas.Add);

        Assert.Equal(["A response"], deltas);
        Assert.Equal("A response", completion.Content);
        Assert.Equal(["", "", "{"], completion.ToolCalls.Select(call => call.ArgumentsJson));
    }

    [Theory]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\n", "before a final event")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":\"bad\"}]}}]}\n\n", "invalid index")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"test__write\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"length\"}]}\n\n", "before completing its tool calls")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"test__write\",\"arguments\":{}}}]}}]}\n\n", "encoded as a JSON string")]
    public async Task OpenAiLlmClient_RejectsInvalidOrTruncatedStreams(string sse, string message)
    {
        using var httpClient = CreateHttpClient(sse, "text/event-stream");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiCompatibleLlmClient(httpClient)
            .StreamCompletionAsync(TestOptions, [], [], null));

        Assert.Contains(message, error.Message);
    }

    [Theory]
    [InlineData("""{"error":{"param":"reasoning_effort","message":"Invalid parameter"}}""", 2)]
    [InlineData("""{"error":{"param":"messages","message":"Unsupported prompt containing reasoning_effort"}}""", 1)]
    [InlineData("""{"error":{"message":"Authentication failed for reasoning_effort request"}}""", 1)]
    public async Task OpenAiLlmClient_OnlyRetriesReasoningParameterErrorsOnce(string json, int expectedRequests)
    {
        var bodies = new List<string>();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(async request =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync());
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiCompatibleLlmClient(httpClient)
            .StreamCompletionAsync(TestOptions with { ThinkingLevel = "high" }, [], [], null));

        Assert.Equal(expectedRequests, bodies.Count);
        Assert.Contains("reasoning_effort", bodies[0]);
        if (expectedRequests == 2)
            Assert.DoesNotContain("reasoning_effort", bodies[1]);
    }

    [Fact]
    public async Task OpenAiLlmClient_RedactsCredentialsAcrossTheEntireException()
    {
        const string secret = "custom!credential";
        const string bearer = "opaque:token+/x=";
        const string message = $"API key {secret}, bEaReR \"{bearer}\", SK-a, rk-proj_xyz and pk-test_123";
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException(
            message, new InvalidOperationException(secret))));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenAiCompatibleLlmClient(httpClient)
            .StreamCompletionAsync(TestOptions with { ApiKey = $" {secret} " }, [], [], null));

        Assert.Null(error.InnerException);
        Assert.Equal("API key [REDACTED], bEaReR \"[REDACTED]\", [REDACTED], [REDACTED] and [REDACTED]", error.Message);
        Assert.DoesNotContain(secret, error.ToString());
        Assert.DoesNotContain(bearer, error.ToString());
        Assert.Equal("[REDACTED]", OpenAiCompatibleLlmClient.SanitizeErrorText("xy", "x", "xy"));
        Assert.Equal("[REDACTED]", OpenAiCompatibleLlmClient.SanitizeErrorText("key sk-a_suffix", "key sk-a"));
    }

    [Fact]
    public async Task OpenAiLlmClient_PropagatesCancellationToTheResponseStream()
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new PendingReadStream();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) })));
        var completion = new OpenAiCompatibleLlmClient(httpClient)
            .StreamCompletionAsync(TestOptions, [], [], null, cancellation.Token);

        await stream.ReadStarted.Task.WaitAsync(TestTimeout);
        cancellation.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion.WaitAsync(TestTimeout));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public async Task PawlyAgentEngine_ExecutesMultiRoundTools_RespectsDenials_AndRollsBackAborts()
    {
        var temp = CreateTempDir();
        try
        {
            var runtime = new PawlyCATRuntime(Path.Combine(temp, "main.db"));
            var gateway = new AgentToolGateway(runtime.Commands);
            var llm = new ScriptedLlmClient();
            var engine = new PawlyAgentEngine(llm, gateway);

            // Round 1: model creates project -> approved -> Round 2: model returns summary.
            llm.Enqueue(_ => new LlmCompletionResult(
                string.Empty,
                [new AgentToolCall("c1", "project__create", "{\"name\":\"GlobalProject\",\"sourceLang\":\"en\",\"targetLang\":\"zh\"}")]));
            llm.Enqueue(messages =>
            {
                Assert.Contains(messages, m => m.Role == "tool" && m.Content!.Contains("GlobalProject"));
                return new LlmCompletionResult("Created GlobalProject.", []);
            });

            var approvals = 0;
            var toolUpdates = new List<AgentToolExecutionUpdate>();
            var turn1 = await engine.RunTurnAsync(
                new AgentTurnContext("global", AgentCallerScope.BuiltInGlobal),
                "Create project GlobalProject",
                new AgentLlmOptions("https://example.invalid", "key", "model"),
                AgentAuthorizationLevel.ManualApproval,
                new AgentTurnCallbacks
                {
                    OnToolExecution = update => toolUpdates.Add(update),
                    RequestManualApprovalAsync = (ctx, _) =>
                    {
                        approvals++;
                        Assert.Equal("project.create", ctx.ToolName);
                        return Task.FromResult(true);
                    }
                });

            Assert.True(turn1.Success);
            Assert.Equal("Created GlobalProject.", turn1.AssistantText);
            Assert.Equal(1, turn1.ToolCallCount);
            Assert.Equal(1, approvals);
            Assert.Equal(2, toolUpdates.Count);

            var listAfterCreate = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
            Assert.Single(listAfterCreate.Data!.Value.EnumerateArray());

            // Denied write must return permission_denied to model and NOT mutate DB.
            llm.Enqueue(_ => new LlmCompletionResult(
                string.Empty,
                [new AgentToolCall("c2", "project__create", "{\"name\":\"BlockedProject\",\"sourceLang\":\"en\",\"targetLang\":\"zh\"}")]));
            llm.Enqueue(messages =>
            {
                Assert.Contains(messages, m => m.Role == "tool" && m.Content!.Contains("permission_denied"));
                return new LlmCompletionResult("Creation was denied.", []);
            });

            var turn2 = await engine.RunTurnAsync(
                new AgentTurnContext("global", AgentCallerScope.BuiltInGlobal),
                "Create another project",
                new AgentLlmOptions("https://example.invalid", "key", "model"),
                AgentAuthorizationLevel.ManualApproval,
                new AgentTurnCallbacks
                {
                    RequestManualApprovalAsync = (_, _) => Task.FromResult(false)
                });

            Assert.True(turn2.Success);
            Assert.Equal("Creation was denied.", turn2.AssistantText);
            var listAfterDeny = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
            Assert.Single(listAfterDeny.Data!.Value.EnumerateArray());

            // Aborting mid-turn rolls back incomplete messages cleanly.
            var countBeforeAbort = engine.GetSessionMessages("global").Count;
            using var abortCts = new CancellationTokenSource();
            llm.Enqueue(_ =>
            {
                abortCts.Cancel();
                abortCts.Token.ThrowIfCancellationRequested();
                return new LlmCompletionResult("never", []);
            });

            var abortedTurn = await engine.RunTurnAsync(
                new AgentTurnContext("global", AgentCallerScope.BuiltInGlobal),
                "Will abort",
                new AgentLlmOptions("https://example.invalid", "key", "model"),
                AgentAuthorizationLevel.FullAccess,
                cancellationToken: abortCts.Token);

            Assert.False(abortedTurn.Success);
            Assert.True(abortedTurn.WasAborted);
            Assert.Equal(countBeforeAbort, engine.GetSessionMessages("global").Count);
        }
        finally
        {
            CleanupTempDir(temp);
        }
    }

    [Fact]
    public async Task PawlyAgentEngine_ReturnsValidationErrorsToModelWithoutApprovingOrRewritingArguments()
    {
        const string initial = """
            {"choices":[{"message":{"tool_calls":[
              {"id":"empty","function":{"name":"test__write","arguments":""}},
              {"id":"invalid","function":{"name":"test__write","arguments":"{"}}
            ]}}]}
            """;
        const string final = """{"choices":[{"message":{"content":"Arguments rejected."}}]}""";
        var requestCount = 0;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(async request =>
        {
            requestCount++;
            if (requestCount == 2)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                var messages = body.RootElement.GetProperty("messages");
                var calls = messages[2].GetProperty("tool_calls");
                Assert.Equal("", calls[0].GetProperty("function").GetProperty("arguments").GetString());
                Assert.Equal("{", calls[1].GetProperty("function").GetProperty("arguments").GetString());
                Assert.Equal("empty", messages[3].GetProperty("tool_call_id").GetString());
                Assert.Equal("invalid", messages[4].GetProperty("tool_call_id").GetString());
                Assert.Contains("validation_error", messages[3].GetProperty("content").GetString());
                Assert.Contains("validation_error", messages[4].GetProperty("content").GetString());
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(requestCount == 1 ? initial : final, Encoding.UTF8, "application/json")
            };
        }));

        var provider = new RecordingToolProvider(MakeTool("test.write", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite));
        var engine = new PawlyAgentEngine(new OpenAiCompatibleLlmClient(httpClient), new AgentToolGateway(new CommandRegistry(), [provider]));
        var approvalCount = 0;
        var turn = await engine.RunTurnAsync(new AgentTurnContext("invalid", AgentCallerScope.BuiltInGlobal),
            "Try writing", TestOptions, AgentAuthorizationLevel.ManualApproval, new AgentTurnCallbacks
            {
                RequestManualApprovalAsync = (_, _) =>
                {
                    approvalCount++;
                    return Task.FromResult(true);
                }
            });

        Assert.True(turn.Success, turn.ErrorMessage);
        Assert.Equal(2, requestCount);
        Assert.Equal(0, approvalCount);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public async Task PawlyAgentEngine_CancelsWaitingTurnAndDoesNotExecuteStaleApproval()
    {
        var provider = new RecordingToolProvider(MakeTool("test.write", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite));
        var llm = new ScriptedLlmClient();
        llm.Enqueue(_ => new LlmCompletionResult("", [new AgentToolCall("first", "test__write", "{}")]));
        var engine = new PawlyAgentEngine(llm, new AgentToolGateway(new CommandRegistry(), [provider]));
        var context = new AgentTurnContext("same", AgentCallerScope.BuiltInGlobal);
        var approvalStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var activeCancellation = new CancellationTokenSource();
        using var queuedCancellation = new CancellationTokenSource();

        var active = engine.RunTurnAsync(context, "First", TestOptions, AgentAuthorizationLevel.ManualApproval,
            new AgentTurnCallbacks
            {
                RequestManualApprovalAsync = (_, token) =>
                {
                    approvalStarted.SetResult(token);
                    return approval.Task;
                }
            }, activeCancellation.Token);
        Assert.Equal(activeCancellation.Token, await approvalStarted.Task.WaitAsync(TestTimeout));
        Assert.Empty(engine.GetSessionMessages(context.SessionId));

        var queued = engine.RunTurnAsync(context, "Queued", TestOptions, AgentAuthorizationLevel.FullAccess,
            cancellationToken: queuedCancellation.Token);
        Assert.False(queued.IsCompleted);
        queuedCancellation.Cancel();
        Assert.True((await queued.WaitAsync(TestTimeout)).WasAborted);

        activeCancellation.Cancel();
        Assert.True((await active.WaitAsync(TestTimeout)).WasAborted);
        approval.SetResult(true);
        Assert.Empty(provider.Calls);
        Assert.Empty(engine.GetSessionMessages(context.SessionId));

        llm.Enqueue(messages =>
        {
            Assert.Equal(["system", "user"], messages.Select(message => message.Role));
            return new LlmCompletionResult("Recovered", []);
        });
        var resumed = await engine.RunTurnAsync(context, "Next", TestOptions, AgentAuthorizationLevel.FullAccess);
        Assert.True(resumed.Success, resumed.ErrorMessage);
    }

    [Fact]
    public async Task PawlyAgentEngine_ClearDuringTurnDiscardsPendingHistoryWithoutBlockingOtherSessions()
    {
        var provider = new RecordingToolProvider(MakeTool("test.write", CommandPermission.Write, AgentToolRiskLevel.HighRiskWrite));
        var llm = new ScriptedLlmClient();
        var engine = new PawlyAgentEngine(llm, new AgentToolGateway(new CommandRegistry(), [provider]));
        var context = new AgentTurnContext("clear", AgentCallerScope.BuiltInGlobal);
        llm.Enqueue(_ => new LlmCompletionResult("Before", []));
        Assert.True((await engine.RunTurnAsync(context, "Initial", TestOptions, AgentAuthorizationLevel.FullAccess)).Success);

        llm.Enqueue(_ => new LlmCompletionResult("", [new AgentToolCall("write", "test__write", "{}")]));
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = engine.RunTurnAsync(context, "Pending", TestOptions, AgentAuthorizationLevel.ManualApproval,
            new AgentTurnCallbacks { RequestManualApprovalAsync = (_, _) => approval.Task });
        Assert.Equal(["Initial", "Before"], engine.GetSessionMessages(context.SessionId).Select(message => message.Content));

        engine.ClearSession(context.SessionId);
        Assert.Empty(engine.GetSessionMessages(context.SessionId));

        llm.Enqueue(_ => new LlmCompletionResult("Independent", []));
        var independent = await engine.RunTurnAsync(context with { SessionId = "other" }, "Other", TestOptions,
            AgentAuthorizationLevel.FullAccess).WaitAsync(TestTimeout);
        Assert.True(independent.Success, independent.ErrorMessage);

        llm.Enqueue(messages =>
        {
            var assistant = Assert.Single(messages, message => message.ToolCalls is { Count: > 0 });
            var result = Assert.Single(messages, message => message.Role == "tool");
            Assert.Equal(Assert.Single(assistant.ToolCalls!).Id, result.ToolCallId);
            return new LlmCompletionResult("Finished", []);
        });
        approval.SetResult(true);
        Assert.True((await active.WaitAsync(TestTimeout)).Success);
        Assert.Empty(engine.GetSessionMessages(context.SessionId));
        Assert.Equal(["Other", "Independent"], engine.GetSessionMessages("other").Select(message => message.Content));
    }

    [Theory]
    [InlineData("callback", 1)]
    [InlineData("duplicate", 0)]
    [InlineData("round limit", 2)]
    public async Task PawlyAgentEngine_FailedToolTurnsKeepCommittedHistoryIntact(string failure, int executions)
    {
        var provider = new RecordingToolProvider(MakeTool("test.read", CommandPermission.Read, AgentToolRiskLevel.Read));
        var llm = new ScriptedLlmClient();
        var engine = new PawlyAgentEngine(llm, new AgentToolGateway(new CommandRegistry(), [provider]));
        var context = new AgentTurnContext("failed", AgentCallerScope.BuiltInGlobal);
        llm.Enqueue(_ => new LlmCompletionResult("Saved", []));
        Assert.True((await engine.RunTurnAsync(context, "Save", TestOptions, AgentAuthorizationLevel.FullAccess)).Success);
        var history = engine.GetSessionMessages(context.SessionId).ToArray();
        llm.Enqueue(_ => new LlmCompletionResult("", [
            new AgentToolCall("first", "test__read", "{}"),
            new AgentToolCall(failure == "duplicate" ? "first" : "second", "test__read", "{}")
        ]));

        var turn = await engine.RunTurnAsync(context, "Run tools", TestOptions with { MaxToolRounds = 1 },
            AgentAuthorizationLevel.FullAccess, new AgentTurnCallbacks
            {
                OnToolExecution = update =>
                {
                    if (failure == "callback" && update.ToolCallId == "second")
                        throw new InvalidOperationException("callback failure");
                }
            });

        Assert.False(turn.Success);
        Assert.Contains(failure, turn.ErrorMessage);
        Assert.Equal(executions, provider.Calls.Count);
        Assert.Equal(history, engine.GetSessionMessages(context.SessionId));
    }

    private static HttpClient CreateHttpClient(string body, string mediaType) =>
        new(new StubHttpMessageHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, mediaType)
        })));

    private sealed class RecordingToolProvider(params AgentToolDefinition[] tools) : IAgentToolProvider
    {
        public List<(string Name, string Arguments)> Calls { get; } = [];

        public IReadOnlyList<AgentToolDefinition> GetTools() => tools;

        public Task<CommandResult<JsonElement?>> ExecuteAsync(string toolName, string inputJson,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((toolName, inputJson));
            return Task.FromResult(CommandResult<JsonElement?>.Ok(null));
        }
    }

    private sealed class PendingReadStream : MemoryStream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pawly-native-agent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try { Directory.Delete(dir, true); }
        catch { /* Ignore temp cleanup failures on Windows. */ }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }

    private sealed class ScriptedLlmClient : ILlmClient
    {
        private readonly Queue<Func<IReadOnlyList<AgentMessage>, LlmCompletionResult>> _responses = new();

        public void Enqueue(Func<IReadOnlyList<AgentMessage>, LlmCompletionResult> responseFactory) =>
            _responses.Enqueue(responseFactory);

        public Task<LlmCompletionResult> StreamCompletionAsync(
            AgentLlmOptions options,
            IReadOnlyList<AgentMessage> messages,
            IReadOnlyList<AgentToolDefinition> tools,
            Action<string>? onTextDelta,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = _responses.Dequeue()(messages);
            if (!string.IsNullOrEmpty(next.Content))
                onTextDelta?.Invoke(next.Content);
            return Task.FromResult(next);
        }
    }
}
