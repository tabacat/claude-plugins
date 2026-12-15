using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

// Plays an opencode run from a script file (the first argument): it reads stdin to the end first, as opencode reads the
// brief, then runs the lines of the script in order:
//   out <text>            prints the text as one stdout line (a JSON event or any text)
//   err <text>            prints the text as one stderr line
//   sleep <seconds>       pauses
//   every <seconds> <text> prints the text again and again, without an end
//   exit <code>           ends with the code (the default is 0)
// The other arguments are ignored: they are the command line of opencode.
// Two more modes stand in for a dev server of `aiflow serve`; they do not read stdin:
//   --listen <port>       accepts connections on 127.0.0.1:<port> until it is killed
//   --print <args…>       prints "args: <args…>" and ends with 1

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: Aiflow.FakeOpencode <script> | --listen <port> | --print <args…>");
    return 2;
}

if (args[0] == "--listen" && args.Length == 2)
{
    var listener = new TcpListener(IPAddress.Loopback, int.Parse(args[1], CultureInfo.InvariantCulture));
    listener.Start();
    Console.WriteLine($"listening on {args[1]}");
    while (true)
    {
        listener.AcceptTcpClient().Dispose();
    }
}

if (args[0] == "--print")
{
    Console.WriteLine("args: " + string.Join(' ', args.Skip(1)));
    return 1;
}

var utf8 = new UTF8Encoding(false);
using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
stdin.ReadToEnd();
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
using var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true, NewLine = "\n" };
foreach (var line in File.ReadAllLines(args[0], utf8))
{
    var space = line.IndexOf(' ', StringComparison.Ordinal);
    var verb = space < 0 ? line : line[..space];
    var rest = space < 0 ? string.Empty : line[(space + 1)..];
    switch (verb)
    {
        case "out":
            stdout.WriteLine(rest);
            break;
        case "err":
            stderr.WriteLine(rest);
            break;
        case "sleep":
            Thread.Sleep(TimeSpan.FromSeconds(Seconds(rest)));
            break;
        case "every":
            var gap = rest.IndexOf(' ', StringComparison.Ordinal);
            var pause = TimeSpan.FromSeconds(Seconds(rest[..gap]));
            while (true)
            {
                stdout.WriteLine(rest[(gap + 1)..]);
                Thread.Sleep(pause);
            }

        case "exit":
            return int.Parse(rest, CultureInfo.InvariantCulture);
        case "":
            break;
        default:
            stderr.WriteLine("unknown script line: " + line);
            return 2;
    }
}

return 0;

static double Seconds(string s) => double.Parse(s, CultureInfo.InvariantCulture);
