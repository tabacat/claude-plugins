using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Mcp;

/// <summary>
/// The MCP server of aiflow for the chat of the Claude app (<c>aiflow_mcp.py</c>): the tasks and the token usage of the
/// projects, read-only. JSON-RPC over stdio, one message per line. A client that knows MCP Apps draws the board from
/// <c>structuredContent</c> with the page <see cref="AppUri"/>; the others show the text.
/// </summary>
/// <param name="projects">The data source.</param>
/// <param name="clock">The clock of the ages and of <c>generated</c>; null: the system one.</param>
public sealed class McpServer(IMcpProjects projects, TimeProvider? clock = null)
{
    /// <summary><c>APP_URI</c>: the resource of the board.</summary>
    public const string AppUri = "ui://aiflow/board.html";

    /// <summary><c>APP_MIME</c>.</summary>
    public const string AppMime = "text/html;profile=mcp-app";

    /// <summary><c>MAX_TASKS</c>: tasks of one project in one answer.</summary>
    public const int MaxTasks = 60;

    /// <summary><c>PROTOCOLS</c>: the newest first; the handshake of <c>initialize</c> is all the server needs.</summary>
    public static readonly IReadOnlyList<string> Protocols = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary><c>ACTIVE_DONE</c>: the finished states, hidden from the active board after a day.</summary>
    public static readonly IReadOnlyList<string> ActiveDone = ["merged", "done", "cancelled", "answered"];

    private const string ResourceName = "mcp/mcp_app.html";

    private readonly McpTools _tools = new(projects, clock);

    /// <summary><c>APP_PAGE.read_text</c>: the page of the board (<c>mcp_app.html</c>, embedded).</summary>
    public static string AppPage()
    {
        using var stream = typeof(McpServer).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The page of the board ({ResourceName}) is not embedded.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        return reader.ReadToEnd();
    }

    /// <summary><c>tools</c>: the tools with titles in the interface language.</summary>
    public static JsonArray ToolList()
    {
        JsonObject Project() => new() { ["type"] = "string", ["description"] = "Project name or part of it. Omit for all projects." };
        JsonObject Meta() => new() { ["ui"] = new JsonObject { ["resourceUri"] = AppUri }, ["ui/resourceUri"] = AppUri };
        JsonObject Annotations() => new() { ["readOnlyHint"] = true, ["openWorldHint"] = false };
        return
        [
            new JsonObject
            {
                ["name"] = "aiflow_tasks",
                ["description"] = "Show the aiflow task board: tasks of the user's projects with stage, PR, what waits for the "
                    + "user, tokens and cost. Use for questions such as \"what is in work\", \"show the tasks of "
                    + "project X\". The board is drawn in the chat: do not repeat the list in your reply, add only "
                    + "a short comment.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["project"] = Project(),
                        ["scope"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("active", "all"),
                            ["description"] = "active (default): tasks in work and tasks finished in the last 24 hours. "
                                + "all: also older finished tasks.",
                        },
                    },
                },
                ["annotations"] = Annotations(),
                ["_meta"] = Meta(),
                ["title"] = Lang.L("Задачи aiflow", "aiflow tasks"),
            },
            new JsonObject
            {
                ["name"] = "aiflow_usage",
                ["description"] = "Show aiflow token usage and cost: by day and model, by project, and the most expensive "
                    + "tasks. The chart is drawn in the chat: do not repeat the numbers in your reply, add only a "
                    + "short comment.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["project"] = Project(),
                        ["days"] = new JsonObject
                        {
                            ["type"] = "integer",
                            ["minimum"] = 1,
                            ["maximum"] = 90,
                            ["description"] = "How many last days to show. Default: 14.",
                        },
                    },
                },
                ["annotations"] = Annotations(),
                ["_meta"] = Meta(),
                ["title"] = Lang.L("Расход токенов aiflow", "aiflow token usage"),
            },
        ];
    }

    /// <summary><c>call_tool</c>: the answer of a tool; an error in the data is an <c>isError</c> result, not a crash.</summary>
    public JsonObject CallTool(string name, JsonObject args)
    {
        if (name is not ("aiflow_tasks" or "aiflow_usage"))
        {
            return Failure($"unknown tool: {name}");
        }

        try
        {
            var (data, text) = name == "aiflow_tasks" ? _tools.Tasks(args) : _tools.Usage(args);
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["structuredContent"] = data,
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Failure($"aiflow: {e.Message}");
        }
    }

    /// <summary><c>handle</c>: the answer to one JSON-RPC message; null: no answer (a notification).</summary>
    public JsonObject? Handle(JsonObject msg)
    {
        var method = msg["method"];
        var id = msg["id"];
        var args = msg["params"] as JsonObject ?? [];
        if (id is null)
        {
            return null;
        }

        JsonObject result;
        switch (JsonRead.AsString(method))
        {
            case "initialize":
                var want = JsonRead.AsString(args["protocolVersion"]);
                result = new JsonObject
                {
                    ["protocolVersion"] = want is not null && Protocols.Contains(want) ? want : Protocols[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject(), ["resources"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "aiflow", ["title"] = "aiflow", ["version"] = BuildInfo.Current },
                };
                break;
            case "ping":
                result = [];
                break;
            case "tools/list":
                result = new JsonObject { ["tools"] = ToolList() };
                break;
            case "tools/call":
                result = CallTool(JsonRead.Str(args["name"]), args["arguments"] as JsonObject ?? []);
                break;
            case "resources/list":
                result = new JsonObject
                {
                    ["resources"] = new JsonArray(new JsonObject
                    {
                        ["uri"] = AppUri,
                        ["name"] = "aiflow board",
                        ["mimeType"] = AppMime,
                        ["description"] = "Task board and token usage of aiflow, drawn in the chat.",
                    }),
                };
                break;
            case "resources/read":
                if (JsonRead.AsString(args["uri"]) != AppUri)
                {
                    return Error(id, -32002, "resource not found");
                }

                result = new JsonObject
                {
                    ["contents"] = new JsonArray(new JsonObject
                    {
                        ["uri"] = AppUri,
                        ["mimeType"] = AppMime,
                        ["text"] = AppPage(),
                        ["_meta"] = new JsonObject { ["ui"] = new JsonObject { ["prefersBorder"] = true } },
                    }),
                };
                break;
            default:
                // server/discover too: a client of a newer protocol goes on to initialize after this error
                return Error(id, -32601, $"method not found: {JsonRead.Str(method)}");
        }

        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
    }

    /// <summary>
    /// <c>serve</c>: reads the lines of <paramref name="stdin"/> until it ends and writes one line of answer for each
    /// message that needs one. A line that is not JSON (or not UTF-8) is a parse error; a value that is not an object
    /// and an empty line get no answer. Returns 0.
    /// </summary>
    public int Serve(Stream stdin, TextWriter stdout)
    {
        var strict = new UTF8Encoding(false, true);
        using var input = new BufferedStream(stdin);
        var line = new List<byte>();
        while (true)
        {
            var next = input.ReadByte();
            if (next >= 0 && next != '\n')
            {
                line.Add((byte)next);
                continue;
            }

            var answer = Answer(line, strict);
            line.Clear();
            if (answer is not null)
            {
                stdout.Write(AiflowJson.Line(answer) + "\n");
                stdout.Flush();
            }

            if (next < 0)
            {
                return 0;
            }
        }
    }

    private JsonObject? Answer(List<byte> raw, UTF8Encoding strict)
    {
        var start = 0;
        var end = raw.Count;
        while (start < end && IsSpace(raw[start]))
        {
            start++;
        }

        while (end > start && IsSpace(raw[end - 1]))
        {
            end--;
        }

        if (start == end)
        {
            return null;
        }

        JsonNode? msg;
        try
        {
            msg = AiflowJson.Parse(strict.GetString([.. raw.Skip(start).Take(end - start)]));
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return Error(null, -32700, "parse error");
        }

        return msg is JsonObject obj ? Handle(obj) : null;
    }

    private static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0b or 0x0c;

    private static JsonObject Failure(string text) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = true,
    };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };
}
