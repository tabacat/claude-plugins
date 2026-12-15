namespace Aiflow.Testing;

/// <summary>
/// The dev server of the <c>aiflow serve</c> tests: <c>Aiflow.FakeOpencode --listen &lt;port&gt;</c> (the test project
/// references it, so it is in the output folder of the tests).
/// </summary>
public static class FakeServer
{
    /// <summary>The program in the output folder of the tests.</summary>
    public static string Exe { get; } = Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "Aiflow.FakeOpencode.exe" : "Aiflow.FakeOpencode");

    /// <summary>The command line of a server on <paramref name="port"/> (a number or the <c>{port}</c> placeholder).</summary>
    public static string Listen(string port) => $"\"{Exe}\" --listen {port}";

    /// <summary>The command line of a program that prints <c>args: …</c> and ends with 1 without opening a port.</summary>
    public static string Print(string args) => $"\"{Exe}\" --print {args}";
}
