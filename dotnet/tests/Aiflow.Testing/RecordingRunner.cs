using Aiflow.Core;

namespace Aiflow.Testing;

/// <summary>One recorded program call.</summary>
public sealed record RecordedCall(IReadOnlyList<string> Cmd, string? Cwd, int Timeout, IReadOnlyDictionary<string, string>? Env);

/// <summary>
/// A fake <see cref="RunProcess"/>: records every call and answers from <see cref="Answer"/> (default exit 0 and no
/// output), as the <c>mock.patch</c> of <c>run</c> in the Python tests.
/// </summary>
public sealed class RecordingRunner
{
    private readonly Lock _gate = new();
    private readonly List<RecordedCall> _calls = [];

    public RecordingRunner(Func<RecordedCall, ProcessResult>? answer = null)
    {
        Answer = answer ?? (call => Result(call));
    }

    /// <summary>The answer to a call.</summary>
    public Func<RecordedCall, ProcessResult> Answer { get; set; }

    /// <summary>The calls so far, in order.</summary>
    public IReadOnlyList<RecordedCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>The argument lists of the calls without the program.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Args => [.. Calls.Select(c => (IReadOnlyList<string>)[.. c.Cmd.Skip(1)])];

    /// <summary>The runner as a delegate.</summary>
    public RunProcess Run => (cmd, cwd, timeout, env) =>
    {
        var call = new RecordedCall([.. cmd], cwd, timeout, env is null ? null : new Dictionary<string, string>(env));
        lock (_gate)
        {
            _calls.Add(call);
        }

        return Answer(call);
    };

    /// <summary>A result for <paramref name="call"/>.</summary>
    public static ProcessResult Result(RecordedCall call, int exitCode = 0, string stdout = "", string stderr = "") =>
        new(call.Cmd, exitCode, stdout, stderr);

    public static implicit operator RunProcess(RecordingRunner runner) => runner.Run;
}
