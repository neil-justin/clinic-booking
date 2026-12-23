using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClinicApi.Assistant;
using Microsoft.Extensions.Options;

namespace ClinicApi.Tests;

public class AssistantTests
{
    [Fact]
    public async Task ToolCall_RunsToolAndAnswersFromItsResult()
    {
        // Arrange
        var handler = new StubHandler(
            ToolCallJson("call_1", "search_slots", "{\"date\":\"2026-12-20\"}"),
            PlainJson("One slot at 09:00 UTC."));
        var assistant = CreateAssistant(handler);
        string? toolArguments = null;

        // Act
        var reply = await assistant.AskAsync(
            "What slots are free on 2026-12-20?",
            arguments =>
            {
                toolArguments = arguments;
                return Task.FromResult("[{\"id\":\"slot-1\"}]");
            },
            CancellationToken.None);

        // Assert
        Assert.Equal("One slot at 09:00 UTC.", reply);
        Assert.Equal("{\"date\":\"2026-12-20\"}", toolArguments);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("\"role\":\"tool\"", handler.Bodies[1]);
        Assert.Contains("\"tool_call_id\":\"call_1\"", handler.Bodies[1]);
        using var secondRequest = JsonDocument.Parse(handler.Bodies[1]);
        var toolMessage = secondRequest.RootElement.GetProperty("messages")
            .EnumerateArray().Last(message => message.GetProperty("role").GetString() == "tool");
        Assert.Equal("[{\"id\":\"slot-1\"}]", toolMessage.GetProperty("content").GetString());
    }

    [Fact]
    public async Task PlainReply_NeverRunsTool()
    {
        // Arrange
        var handler = new StubHandler(PlainJson("We open at 9am."));
        var assistant = CreateAssistant(handler);

        // Act
        var reply = await assistant.AskAsync(
            "When do you open?",
            _ => throw new InvalidOperationException("tool must not run"),
            CancellationToken.None);

        // Assert
        Assert.Equal("We open at 9am.", reply);
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task ClinicInfoTool_RunsThroughNamedHandler()
    {
        // Arrange
        var handler = new StubHandler(
            ToolCallJson("call_1", "search_clinic_info", "{\"query\":\"what to bring\"}"),
            PlainJson("Bring a photo ID."));
        var assistant = CreateAssistant(handler);
        string? calledName = null;
        string? calledArguments = null;

        // Act
        var reply = await assistant.AskAsync(
            "What should I bring?",
            (name, arguments) =>
            {
                calledName = name;
                calledArguments = arguments;
                return Task.FromResult("[{\"title\":\"What to bring\",\"content\":\"Bring a photo ID.\"}]");
            },
            CancellationToken.None);

        // Assert
        Assert.Equal("Bring a photo ID.", reply);
        Assert.Equal("search_clinic_info", calledName);
        Assert.Equal("{\"query\":\"what to bring\"}", calledArguments);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("\"name\":\"search_clinic_info\"", handler.Bodies[0]);
        Assert.Contains("photo ID", handler.Bodies[1]);
    }

    [Fact]
    public async Task PlainReplyWithUnverifiedTime_IsReplaced()
    {
        // Arrange
        var handler = new StubHandler(PlainJson("There is a slot at 09:00 UTC."));
        var assistant = CreateAssistant(handler);

        // Act
        var reply = await assistant.AskAsync(
            "When do you open?",
            _ => Task.FromResult("[]"),
            CancellationToken.None);

        // Assert
        Assert.Equal(AssistantGuardrails.UngroundedReply, reply);
    }

    [Fact]
    public async Task GroundedClockTime_IsKept()
    {
        // Arrange
        var handler = new StubHandler(
            ToolCallJson("call_1", "search_slots", "{\"date\":\"2026-12-20\"}"),
            PlainJson("There is a slot at 09:00 UTC."));
        var assistant = CreateAssistant(handler);

        // Act
        var reply = await assistant.AskAsync(
            "What slots are free on 2026-12-20?",
            _ => Task.FromResult("[{\"id\":\"slot-1\"}]"),
            CancellationToken.None);

        // Assert
        Assert.Equal("There is a slot at 09:00 UTC.", reply);
    }

    [Fact]
    public async Task UnknownTool_FeedsErrorToModelThenAnswers()
    {
        // Arrange
        var handler = new StubHandler(
            ToolCallJson("call_1", "delete_booking", "{}"),
            PlainJson("I cannot do that."));
        var assistant = CreateAssistant(handler);
        var toolCalled = false;

        // Act
        var reply = await assistant.AskAsync(
            "Delete my booking",
            _ =>
            {
                toolCalled = true;
                return Task.FromResult("{}");
            },
            CancellationToken.None);

        // Assert
        Assert.Equal("I cannot do that.", reply);
        Assert.False(toolCalled);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("unknown_tool", handler.Bodies[1]);
    }

    [Fact]
    public async Task ToolFailure_FeedsErrorToModelThenAnswers()
    {
        // Arrange
        var handler = new StubHandler(
            ToolCallJson("call_1", "search_slots", "{\"date\":\"2026-12-20\"}"),
            PlainJson("Sorry, I cannot check that right now."));
        var assistant = CreateAssistant(handler);

        // Act
        var reply = await assistant.AskAsync(
            "What slots are free on 2026-12-20?",
            _ => throw new InvalidOperationException("tool failed"),
            CancellationToken.None);

        // Assert
        Assert.Equal("Sorry, I cannot check that right now.", reply);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("tool_failed", handler.Bodies[1]);
    }

    [Fact]
    public async Task EndlessToolCalls_StopsAtBound()
    {
        // Arrange
        var handler = new StubHandler(
            repeat: ToolCallJson("call_1", "search_slots", "{\"date\":\"2026-12-20\"}"));
        var assistant = CreateAssistant(handler);

        // Act
        var reply = await assistant.AskAsync(
            "What slots are free?",
            _ => Task.FromResult("[]"),
            CancellationToken.None);

        // Assert
        Assert.StartsWith("I could not get a complete answer", reply);
        Assert.Equal(3, handler.Bodies.Count);
    }

    [Fact]
    public async Task Request_CapsCompletionTokensAndReportsUsage()
    {
        // Arrange
        var handler = new StubHandler(ChatJson(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = "Hi.",
        }, totalTokens: 123).ToJsonString());
        var assistant = CreateAssistant(handler);
        var usage = new List<int>();

        // Act
        var reply = await assistant.AskAsync(
            "Hi",
            _ => Task.FromResult("[]"),
            CancellationToken.None,
            (tokens, _) =>
            {
                usage.Add(tokens);
                return Task.CompletedTask;
            });

        // Assert
        Assert.Equal("Hi.", reply);
        Assert.Contains("\"max_completion_tokens\":256", handler.Bodies[0]);
        Assert.Equal(123, Assert.Single(usage));
    }

    [Fact]
    public async Task UpstreamError_Throws()
    {
        // Arrange
        var handler = new StubHandler(statusCode: HttpStatusCode.Unauthorized);
        var assistant = CreateAssistant(handler);

        // Act
        var act = () => assistant.AskAsync(
            "What slots are free?",
            _ => Task.FromResult("[]"),
            CancellationToken.None);

        // Assert
        await Assert.ThrowsAsync<HttpRequestException>(act);
    }

    private static GroqAssistant CreateAssistant(StubHandler handler) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("http://groq.test/v1/") },
            Options.Create(new GroqOptions
            {
                ApiKey = "test-key",
                Model = "test-model",
                BaseUrl = "http://groq.test/v1/",
            }));

    private static string PlainJson(string content) =>
        ChatJson(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = content,
        }).ToJsonString();

    private static string ToolCallJson(string id, string name, string arguments) =>
        ChatJson(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = null,
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = id,
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = name,
                    ["arguments"] = arguments,
                },
            }),
        }).ToJsonString();

    private static JsonObject ChatJson(JsonObject message, int totalTokens = 10) => new()
    {
        ["choices"] = new JsonArray(new JsonObject { ["message"] = message }),
        ["usage"] = new JsonObject { ["total_tokens"] = totalTokens },
    };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<string> _responses;
        private readonly string? _repeat;
        private readonly HttpStatusCode _statusCode;

        public StubHandler(params string[] responses)
            : this(HttpStatusCode.OK, null, responses)
        {
        }

        private StubHandler(HttpStatusCode statusCode, string? repeat, params string[] responses)
        {
            _statusCode = statusCode;
            _repeat = repeat;
            _responses = new Queue<string>(responses);
        }

        public StubHandler(string? repeat = null, HttpStatusCode statusCode = HttpStatusCode.OK)
            : this(statusCode, repeat)
        {
        }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));

            if (_statusCode != HttpStatusCode.OK)
                return new HttpResponseMessage(_statusCode);

            var body = _responses.Count > 0 ? _responses.Dequeue() : _repeat
                ?? throw new InvalidOperationException("No stubbed Groq response left.");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
