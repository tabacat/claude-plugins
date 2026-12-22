using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow;

/// <summary>
/// The background commands that the queue starts for a task: <c>setup-worktree</c> (the <c>worktree_setup</c> commands
/// in a new worktree), <c>after-merge</c> (the <c>after_merge</c> commands in the project after the merge) and
/// <c>drop-worktree</c> (the removal of the worktree of a finished task). Each one writes its result to
/// <c>runs/&lt;id&gt;/</c>, where the Dispatcher reads it.
/// </summary>
public static class WorktreeCommands
{
    /// <summary><c>SETUP_COMMAND_TIMEOUT</c>: seconds for one user command.</summary>
    public static double CommandTimeout { get; set; } = 20 * 60;

    /// <summary><c>SETUP_CHECKOUT_WAIT</c>: seconds to wait until git has checked out the files of a new worktree.</summary>
    public static double CheckoutWait { get; set; } = 5 * 60;

    // FILE_ATTRIBUTE_REPARSE_POINT: a link or a junction on Windows
    private const FileAttributes ReparsePoint = FileAttributes.ReparsePoint;

    /// <summary>
    /// <c>PS_WRAPPER</c>: the wrapper of a user command in PowerShell. The output is UTF-8 without a BOM (the log is
    /// read as UTF-8). The exit code is the code of the last external program, even when a successful cmdlet came after
    /// it (<c>python x.py; Write-Host done</c>): without an explicit exit PowerShell gives 0 though the program failed.
    /// A failed cmdlet without a program code is 1. The command is in its own file <c>user.ps1</c> beside it and is not
    /// put into the text of the wrapper: else its parse error would break the load of the wrapper itself (so it was with
    /// the cmd.exe command <c>if not exist x mklink /J x y</c>). The wrapper first parses the command with the PowerShell
    /// parser: no errors, it runs in PowerShell; errors, it runs in cmd.exe (old settings with cmd.exe commands keep
    /// working). The note line for the log comes in <c>AIFLOW_CMD_NOTE</c>.
    /// </summary>
    public const string PsWrapper = """
        $ProgressPreference = 'SilentlyContinue'
        try { $OutputEncoding = [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }
        try { $PSStyle.OutputRendering = 'PlainText' } catch { }
        $userFile = Join-Path $PSScriptRoot 'user.ps1'
        $text = [System.IO.File]::ReadAllText($userFile, (New-Object System.Text.UTF8Encoding $true))
        $tokens = $null
        $errs = $null
        [void][System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errs)
        if ($errs -and $errs.Count -gt 0) {
          Write-Host $env:AIFLOW_CMD_NOTE
          $psi = New-Object System.Diagnostics.ProcessStartInfo
          $psi.FileName = 'cmd.exe'
          $psi.Arguments = '/d /s /c "' + $text + '"'
          $psi.UseShellExecute = $false
          $p = [System.Diagnostics.Process]::Start($psi)
          $p.WaitForExit()
          exit $p.ExitCode
        }
        # the command and the check of its code go in one block: $? after the command sees the last statement of the command itself
        $tail = @'

        $ok = $?
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        if (-not $ok) { exit 1 }
        exit 0
        '@
        . ([scriptblock]::Create('$global:LASTEXITCODE = 0' + "`n" + $text + "`n" + $tail))

        """;

    private static readonly UTF8Encoding Utf8Bom = new(true);

    /// <summary>
    /// <c>aiflow setup-worktree|after-merge|drop-worktree</c>: parses the arguments as argparse does, then finds the
    /// project with <paramref name="root"/> and runs the command in it. Returns the exit code.
    /// </summary>
    public static int Command(string command, IReadOnlyList<string> args, Func<string> root, TextWriter stdout, TextWriter stderr)
    {
        var (usage, required, options) = command switch
        {
            "after-merge" => ("usage: aiflow after-merge [-h] --id ID [--from FROM_INDEX]", new[] { "--id" },
                new[] { "  -h, --help         show this help message and exit", "  --id ID", "  --from FROM_INDEX" }),
            _ => ($"usage: aiflow {command} [-h] --id ID --dir DIR", new[] { "--id", "--dir" },
                new[] { "  -h, --help  show this help message and exit", "  --id ID", "  --dir DIR" }),
        };
        var known = command == "after-merge" ? new[] { "--id", "--from" } : ["--id", "--dir"];
        var values = new Dictionary<string, string>();
        var extra = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                stdout.WriteLine(usage);
                stdout.WriteLine();
                stdout.WriteLine("options:");
                foreach (var option in options)
                {
                    stdout.WriteLine(option);
                }

                return 0;
            }

            var eq = arg.IndexOf('=', StringComparison.Ordinal);
            var name = eq > 0 ? arg[..eq] : arg;
            if (!known.Contains(name))
            {
                extra.Add(arg);
                continue;
            }

            if (eq > 0)
            {
                values[name] = arg[(eq + 1)..];
            }
            else if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                values[name] = args[++i];
            }
            else
            {
                return Usage(stderr, usage, command, $"argument {name}: expected one argument");
            }
        }

        var missing = required.Where(r => !values.ContainsKey(r)).ToList();
        if (missing.Count > 0)
        {
            return Usage(stderr, usage, command, "the following arguments are required: " + string.Join(", ", missing));
        }

        if (extra.Count > 0)
        {
            return Usage(stderr, usage, command, "unrecognized arguments: " + string.Join(' ', extra));
        }

        var from = 0;
        if (values.TryGetValue("--from", out var text) && !int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out from))
        {
            return Usage(stderr, usage, command, $"argument --from: invalid int value: '{text}'");
        }

        return command switch
        {
            "setup-worktree" => SetupWorktree(values["--id"], values["--dir"], root(), stdout),
            "after-merge" => AfterMerge(values["--id"], from, root(), stdout),
            _ => DropWorktree(values["--id"], values["--dir"], root(), stdout),
        };
    }

    private static int Usage(TextWriter stderr, string usage, string command, string message)
    {
        stderr.WriteLine(usage);
        stderr.WriteLine($"aiflow {command}: error: {message}");
        return 2;
    }

    /// <summary>
    /// <c>wait_for_checkout</c>: waits until git has checked out the files of a new worktree. <c>claude --worktree</c>
    /// creates the folder at once, and the files come later: so it was, the setup started a second later and
    /// <c>dotnet restore</c> did not find the solution. Ready when the worktree has its index: <c>git worktree add</c>
    /// writes it at the end of the checkout. False: the wait ran out.
    /// </summary>
    public static bool WaitForCheckout(string path)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var git = Path.Combine(path, ".git");
            if (File.Exists(git) || Directory.Exists(git))
            {
                try
                {
                    var p = ProcessRunner.Start(["git", "rev-parse", "--git-path", "index"], path, 60);
                    var index = p.Stdout.Trim();
                    if (p.ExitCode == 0 && index.Length > 0 && File.Exists(Path.IsPathRooted(index) ? index : Path.Combine(path, index)))
                    {
                        return true;
                    }
                }
                catch (Exception e) when (e is FileNotFoundException or RunTimeoutException or IOException)
                {
                    // no git or no answer: the wait goes on until its end
                }
            }

            if (deadline.Elapsed.TotalSeconds >= CheckoutWait)
            {
                return false;
            }

            Thread.Sleep(1000);
        }
    }

    /// <summary>
    /// <c>cmd_setup_worktree</c>: runs the <c>worktree_setup</c> commands in the worktree of the task. The queue starts
    /// it (<c>Dispatcher.SetupWorktree</c>); the output of the commands goes to <c>.aiflow/&lt;id&gt;/setup.log</c>, the
    /// result to <c>.aiflow/&lt;id&gt;/setup.json</c>.
    /// </summary>
    public static int SetupWorktree(string id, string dir, string root, TextWriter stdout)
    {
        var store = new Store(root);
        var cmds = Commands(store.Config(), "worktree_setup");
        var result = new JsonObject { ["status"] = "done", ["at"] = Time.Iso(), ["commands"] = cmds.Count };
        if (cmds.Count > 0 && !WaitForCheckout(dir))
        {
            var wait = CheckoutWait.ToString(CultureInfo.InvariantCulture);
            Print(stdout, $"{Time.Iso()} " + Lang.L($"git не закончил выкладку файлов в {dir} за {wait} с — запускаю как есть",
                $"git did not finish the checkout in {dir} in {wait} s; running anyway"));
        }

        Update(result, RunCommands(cmds, dir, stdout));
        result["at"] = Time.Iso();
        PyJson.Write(Path.Combine(store.Runs, id, "setup.json"), result);
        Print(stdout, $"{Time.Iso()} " + Lang.L("подготовка рабочей копии: ", "worktree setup: ") + Py.Str(result["status"]));
        return Py.Str(result["status"]) == "done" ? 0 : 1;
    }

    /// <summary>
    /// <c>powershell</c>: the PowerShell for the user commands on Windows: pwsh (7), else powershell.exe (5.1). Null on
    /// the other systems or when PowerShell is not found: then the commands go through the system shell.
    /// </summary>
    public static string? Powershell(IReadOnlyDictionary<string, string>? env = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var path = env is null
            ? Environment.GetEnvironmentVariable("PATH")
            : env.FirstOrDefault(x => x.Key.Equals("PATH", StringComparison.OrdinalIgnoreCase)).Value;
        return WhichIn("pwsh", path) ?? WhichIn("powershell.exe", path);
    }

    /// <summary>
    /// <c>command_argv</c>: what runs the user command. On Windows the file <paramref name="script"/> with
    /// <see cref="PsWrapper"/> through <c>-File</c>: so the errors go to the log as text (with <c>-EncodedCommand</c>
    /// PowerShell writes them to stderr as CLIXML), and the quotes of the command need no escaping. The files are UTF-8
    /// with a BOM: without it Windows PowerShell 5.1 reads them in the ANSI code page. Null: the system shell.
    /// </summary>
    public static IReadOnlyList<string>? CommandArgv(string cmd, string script, IReadOnlyDictionary<string, string>? env = null)
    {
        var exe = Powershell(env);
        if (exe is null)
        {
            return null;
        }

        File.WriteAllText(Path.Combine(Path.GetDirectoryName(script)!, "user.ps1"), cmd, Utf8Bom);
        File.WriteAllText(script, PsWrapper, Utf8Bom);
        return [exe, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script];
    }

    /// <summary>
    /// <c>run_commands</c>: runs the commands one by one: on Windows in PowerShell, on the other systems in the system
    /// shell; after a failure the next ones do not run. <paramref name="onCommand"/>(index, command, code or null) is
    /// called before (null) and after each command. <paramref name="outputs"/>: the output files (stdout and stderr),
    /// one per command; a file is made anew when its command starts. Without one, the output goes to the output of
    /// this process. Gives <c>{}</c> or <c>{status: failed, command, code}</c>.
    /// </summary>
    public static JsonObject RunCommands(IReadOnlyList<string> cmds, string cwd, TextWriter stdout,
        IReadOnlyDictionary<string, string>? env = null, Action<int, string, int?>? onCommand = null,
        IReadOnlyList<string?>? outputs = null)
    {
        var full = Environ(env);
        var key = full.Keys.FirstOrDefault(k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
        full[key] = ClaudeEnv.DedupePath(full.GetValueOrDefault(key, string.Empty)); // a long PATH with repeats: cmd.exe did not find python in it
        full["NO_COLOR"] = "1"; // no colour escape codes in the log
        full["AIFLOW_CMD_NOTE"] = Lang.L("PowerShell не разбирает команду; запускаю её в cmd.exe",
            "PowerShell cannot parse the command; running it in cmd.exe");
        var tmp = Directory.CreateTempSubdirectory("aiflow-cmd-");
        try
        {
            return Run(cmds, cwd, full, Path.Combine(tmp.FullName, "command.ps1"), stdout, onCommand, outputs);
        }
        finally
        {
            try
            {
                tmp.Delete(recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // TemporaryDirectory of Python: a file still in use stays in the temp folder
            }
        }
    }

    private static JsonObject Run(IReadOnlyList<string> cmds, string cwd, Dictionary<string, string> env, string script,
        TextWriter stdout, Action<int, string, int?>? onCommand, IReadOnlyList<string?>? outputs)
    {
        for (var index = 0; index < cmds.Count; index++)
        {
            var cmd = cmds[index];
            Print(stdout, $"{Time.Iso()} $ {cmd}");
            onCommand?.Invoke(index, cmd, null);
            var output = outputs is not null && index < outputs.Count ? outputs[index] : null;
            int code;
            try
            {
                // the user writes the commands in the project settings as they would in a terminal
                var argv = CommandArgv(cmd, script, env) ?? SystemShell(cmd, env);
                code = RunOne(argv, cwd, env, string.IsNullOrEmpty(output) ? null : output);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
            {
                Print(stdout, $"{Time.Iso()} {e.Message}");
                code = -2;
            }

            onCommand?.Invoke(index, cmd, code);
            if (code != 0)
            {
                return new JsonObject { ["status"] = "failed", ["command"] = cmd, ["code"] = code };
            }
        }

        return [];
    }

    // shell=True of Python: COMSPEC (cmd.exe) with /d /s /c on Windows, /bin/sh -c elsewhere
    private static string[] SystemShell(string cmd, Dictionary<string, string> env)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ["/bin/sh", "-c", cmd];
        }

        var comspec = env.FirstOrDefault(e => string.Equals(e.Key, "COMSPEC", StringComparison.OrdinalIgnoreCase)).Value;
        return [string.IsNullOrEmpty(comspec) ? "cmd.exe" : comspec, "/d", "/s", "/c", cmd];
    }

    // One command: its output to the file (stdout and stderr together) or to the output of this process. Past the time
    // limit the whole process tree is killed and the code is -1.
    private static int RunOne(IReadOnlyList<string> argv, string cwd, Dictionary<string, string> env, string? output)
    {
        var info = new ProcessStartInfo(argv[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = output is not null,
            RedirectStandardError = output is not null,
        };
        foreach (var arg in argv.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment.Clear();
        foreach (var (key, value) in env)
        {
            info.Environment[key] = value;
        }

        FileStream? file = null;
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            file = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        }

        try
        {
            using var process = Process.Start(info) ?? throw new IOException(argv[0]);
            process.StandardInput.Close(); // stdin=DEVNULL
            Task[] copies = file is null
                ? []
                : [Copy(process.StandardOutput.BaseStream, file), Copy(process.StandardError.BaseStream, file)];
            if (!process.WaitForExit(TimeSpan.FromSeconds(CommandTimeout)))
            {
                ProcessRunner.KillTree(process);
                Task.WaitAll(copies, TimeSpan.FromSeconds(10));
                return -1;
            }

            process.WaitForExit();
            Task.WaitAll(copies, TimeSpan.FromSeconds(10));
            return process.ExitCode;
        }
        finally
        {
            file?.Dispose();
        }
    }

    // Both output streams go into one file, as stderr=STDOUT: the writes are kept whole under a lock.
    private static Task Copy(Stream from, FileStream to) => Task.Run(() =>
    {
        var buffer = new byte[8192];
        int n;
        while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
        {
            lock (to)
            {
                to.Write(buffer, 0, n);
                to.Flush();
            }
        }
    });

    /// <summary>
    /// <c>cmd_after_merge</c>: runs the <c>after_merge</c> commands in the project folder after the merge of the task,
    /// from the script <paramref name="fromIndex"/>. The queue starts it (<c>Dispatcher.RunAfterMerge</c>); the output of
    /// each command goes to <c>.aiflow/&lt;id&gt;/after_merge/&lt;i&gt;.log</c>, the command headers and codes to
    /// <c>.aiflow/&lt;id&gt;/after_merge.log</c>, the result to <c>.aiflow/&lt;id&gt;/after_merge.json</c>.
    /// </summary>
    public static int AfterMerge(string id, int fromIndex, string root, TextWriter stdout)
    {
        var store = new Store(root);
        var cfg = store.Config();
        var cmds = Commands(cfg, "after_merge");
        var t = store.Task(id) ?? [];
        var env = Environ(null);
        env["AIFLOW_TASK"] = id;
        env["AIFLOW_PR"] = Py.Truthy(t["pr"]) ? Py.Str(t["pr"]) : string.Empty;
        env["AIFLOW_BASE"] = Py.Truthy(cfg["base_branch"]) ? Py.Str(cfg["base_branch"]) : string.Empty;
        var start = Math.Max(0, fromIndex);
        var prior = Py.Or((Py.Or(t["after_merge"], null) as JsonObject)?["scripts"], null) as JsonArray ?? [];
        var scripts = new List<JsonObject>();
        for (var i = 0; i < cmds.Count; i++)
        {
            var p = i < prior.Count && prior[i] is JsonObject o && Py.AsString(o["cmd"]) == cmds[i] ? o : null;
            var keep = p is not null && (i < start || (i > start && Py.AsString(p["status"]) == "ok"));
            scripts.Add(keep
                ? (JsonObject)p!.DeepClone()
                : new JsonObject { ["cmd"] = cmds[i], ["status"] = "wait", ["code"] = null, ["at"] = null, ["started"] = null });
        }

        var todo = Enumerable.Range(start, Math.Max(0, scripts.Count - start))
            .Where(i => i == start || Py.AsString(scripts[i]["status"]) != "ok")
            .ToList();
        var progress = Path.Combine(store.Runs, id, "after_merge.json");
        var logs = Path.Combine(store.Runs, id, "after_merge");
        JsonArray Rows() => [.. scripts.Select(s => s.DeepClone())];

        void OnCommand(int k, string cmd, int? code)
        {
            var s = scripts[todo[k]];
            s["status"] = code is null ? "run" : code == 0 ? "ok" : "fail";
            s["code"] = code;
            s["at"] = Time.Iso();
            if (code is null)
            {
                s["started"] = s["at"]!.DeepClone();
            }

            PyJson.Write(progress, new JsonObject { ["at"] = Time.Iso(), ["scripts"] = Rows() });
        }

        PyJson.Write(progress, new JsonObject { ["at"] = Time.Iso(), ["scripts"] = Rows() });
        var result = new JsonObject { ["status"] = "done", ["commands"] = cmds.Count };
        Update(result, RunCommands([.. todo.Select(i => cmds[i])], root, stdout, env, OnCommand,
            [.. todo.Select(i => Path.Combine(logs, $"{i}.log"))]));
        foreach (var i in todo.Where(i => Py.AsString(scripts[i]["status"]) == "wait"))
        {
            scripts[i]["status"] = "skip";
        }

        result["at"] = Time.Iso();
        result["scripts"] = Rows();
        PyJson.Write(progress, result);
        Print(stdout, $"{Time.Iso()} " + Lang.L("команды после мержа: ", "after-merge commands: ") + Py.Str(result["status"]));
        return Py.Str(result["status"]) == "done" ? 0 : 1;
    }

    /// <summary>
    /// <c>wipe_tree</c>: removes the folder with all its content. Gives the bytes freed and the first error (or "").
    /// Links and junctions are removed themselves, without what they point to: a worktree may have a junction
    /// <c>node_modules</c>, and a walk through it would erase a folder of someone else. Read-only files are removed too.
    /// The <c>.git</c> file (the link of the worktree to the repository) goes last: if the removal breaks off, git still
    /// sees the worktree. Errors do not stop the walk: all that can be removed is removed, the first error is returned.
    /// </summary>
    public static (long Freed, string Error) WipeTree(string path)
    {
        long freed = 0;
        var first = string.Empty;
        var @base = PyPath.Resolve(path);

        void Fail(Exception e, string p)
        {
            if (first.Length == 0)
            {
                first = e.Message.Contains(p, StringComparison.Ordinal) ? e.Message : $"{e.Message}: {p}";
            }
        }

        void RmEntry(FileSystemInfo entry)
        {
            try
            {
                if ((entry.Attributes & ReparsePoint) != 0 || entry.LinkTarget is not null)
                {
                    try
                    {
                        Directory.Delete(entry.FullName); // a junction or a link to a folder
                    }
                    catch (IOException)
                    {
                        File.Delete(entry.FullName);
                    }

                    return;
                }

                if (entry is DirectoryInfo dir)
                {
                    Walk(dir);
                    Directory.Delete(dir.FullName);
                    return;
                }

                var file = (FileInfo)entry;
                var size = file.Length;
                if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    file.Attributes &= ~FileAttributes.ReadOnly;
                }

                file.Delete();
                freed += size;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Fail(e, entry.FullName);
            }
        }

        void Walk(DirectoryInfo dir)
        {
            List<FileSystemInfo> entries;
            try
            {
                entries = [.. dir.EnumerateFileSystemInfos()];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Fail(e, dir.FullName);
                return;
            }

            var last = new List<FileSystemInfo>();
            foreach (var e in entries)
            {
                if (dir.FullName == @base && e.Name == ".git")
                {
                    last.Add(e);
                    continue;
                }

                RmEntry(e);
            }

            foreach (var item in last.Where(_ => first.Length == 0))
            {
                RmEntry(item); // .git only when all the rest is removed
            }
        }

        Walk(new DirectoryInfo(@base));
        if (first.Length == 0)
        {
            try
            {
                Directory.Delete(@base);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                first = $"{e.Message}: {path}";
            }
        }

        return (freed, first);
    }

    /// <summary>
    /// <c>is_worktree_root</c>: <paramref name="path"/> is the root of its own git worktree, not a folder inside
    /// another one: git looks for the repository up the tree.
    /// </summary>
    public static bool IsWorktreeRoot(string path)
    {
        var git = Path.Combine(path, ".git");
        if (!File.Exists(git) && !Directory.Exists(git))
        {
            return false;
        }

        try
        {
            var p = ProcessRunner.Start(["git", "rev-parse", "--show-toplevel"], path, 60);
            return p.ExitCode == 0 && PyPath.Same(p.Stdout.Trim(), path);
        }
        catch (Exception e) when (e is FileNotFoundException or RunTimeoutException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>cmd_drop_worktree</c>: removes the worktree of a finished task. The queue starts it
    /// (<c>Dispatcher.DropWorktree</c>). Uncommitted work (and new files, except the ignored ones) goes to
    /// <c>git stash</c>: the worktree is removed, the work is not. The branch stays. The result is in
    /// <c>.aiflow/&lt;id&gt;/worktree.json</c>.
    /// </summary>
    public static int DropWorktree(string id, string dir, string root, TextWriter stdout)
    {
        dir = PyPath.Pure(dir); // str(Path(dir)): a retry spelled differently is the same folder
        var store = new Store(root);
        var output = Path.Combine(store.Runs, id, "worktree.json");
        var prev = PyJson.Read(output) as JsonObject ?? [];
        var result = new JsonObject { ["at"] = Time.Iso(), ["dir"] = dir };
        if (Py.AsString(prev["dir"]) == dir)
        {
            // what the earlier tries did stays in the result, also when this one fails early
            foreach (var key in new[] { "started", "stashed", "freed" })
            {
                if (prev[key] is { } value)
                {
                    result[key] = value.DeepClone();
                }
            }
        }

        int Finish(string status, string? error = null, long? freed = null)
        {
            result["status"] = status;
            result["at"] = Time.Iso();
            if (error is not null)
            {
                result["error"] = error;
            }

            if (freed is not null)
            {
                result["freed"] = freed;
            }

            PyJson.Write(output, result);
            Print(stdout, $"{Time.Iso()} " + Lang.L($"рабочая копия {id}: {status}", $"worktree {id}: {status}")
                + (string.IsNullOrEmpty(error) ? string.Empty : $" — {error}"));
            return status == "done" ? 0 : 1;
        }

        string home, real;
        try
        {
            home = PyPath.Resolve(Path.Combine(root, ".claude", "worktrees"));
            real = PyPath.Resolve(dir);
        }
        catch (IOException e)
        {
            return Finish("failed", error: e.Message);
        }

        // only the folder of this task in .claude/worktrees is removed: never the repository itself or anything near it
        if (Path.GetDirectoryName(real) is not { } parent || !PyPath.Same(parent, home) || Path.GetFileName(real) != id)
        {
            return Finish("failed", error: Lang.L($"{dir} — не рабочая копия задачи {id}", $"{dir} is not the worktree of the task {id}"));
        }

        // claude --worktree locks the worktree (git worktree lock), and prune does not touch locked entries: the folder
        // is gone, and git worktree list still shows it. The lock is taken off first, while git still knows the path
        Git(root, "worktree", "unlock", real);
        if (!Directory.Exists(real))
        {
            Git(root, "worktree", "prune");
            return Finish("done", freed: Py.Int(Py.Or(prev["freed"], null)) ?? 0);
        }

        var started = Py.Truthy(result["started"]);
        if (!IsWorktreeRoot(real))
        {
            // The folder is there, and the git worktree in it is not (its .git is gone: an empty folder that a removal left
            // behind, or the rest of a half-removed one). git status and git stash here would go up to the main folder of
            // the project: so it was, stash --include-untracked took .aiflow/ from it (the queue decided the project was
            // removed), .claude/launch.json and other untracked files
            if (!started)
            {
                result["not_a_worktree"] = true;
            }
        }
        else
        {
            if (started)
            {
                // the last try removed a part of the files: bring them back, or git would take them for changes.
                // checkout-index creates only the missing files (its exit code is 1 when a changed file is there
                // already), and with .gitignore back the ignored files stay ignored
                Git(real, "checkout-index", "--all", "--quiet", "--index");
                var gone = Git(real, "ls-files", "--deleted");
                if (gone.ExitCode != 0 || gone.Stdout.Trim().Length > 0)
                {
                    return Finish("failed", error: "git checkout-index: " + Head(gone));
                }
            }

            var st = Status(real);
            if (st.ExitCode != 0)
            {
                return Finish("failed", error: "git status: " + Head(st));
            }

            if (st.Stdout.Trim().Length > 0)
            {
                var msg = Lang.L($"aiflow: {id} — незакоммиченное из рабочей копии перед её удалением",
                    $"aiflow: {id}: uncommitted changes from the worktree before it was removed");
                var before = StashTop(real);
                var sp = Git(real, "stash", "push", "--include-untracked", "-m", msg);
                if (sp.ExitCode != 0)
                {
                    return Finish("failed", error: "git stash: " + Head(sp));
                }

                if (StashTop(real) != before)
                {
                    result["stashed"] = msg;
                    Print(stdout, $"{Time.Iso()} " + Lang.L($"незакоммиченное сохранено: git stash list → «{msg}»",
                        $"uncommitted changes saved: git stash list → \"{msg}\""));
                }

                // git stash succeeds and still leaves some things where they are (changes inside a submodule, a
                // repository nested in the worktree): the folder is removed only when nothing is left to save
                var left = Status(real);
                if (left.ExitCode != 0)
                {
                    return Finish("failed", error: "git status: " + Head(left));
                }

                var paths = left.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => l.Length > 3).Select(l => l[3..].TrimEnd('\r')).ToList();
                if (paths.Count > 0)
                {
                    var shown = string.Join(", ", paths.Take(3)) + (paths.Count > 3 ? ", …" : string.Empty);
                    return Finish("failed", error: Lang.L($"git stash не сохранил: {shown}", $"git stash did not save: {shown}"));
                }
            }
        }

        result["started"] = true;
        WriteDeleting(output, result);
        var (freedNow, wipeError) = WipeTree(real);
        Git(root, "worktree", "prune");
        var total = freedNow + (Py.Int(Py.Or(prev["freed"], null)) ?? 0);
        if (wipeError.Length > 0 && (Directory.Exists(real) || File.Exists(real)))
        {
            return Finish("failed", error: wipeError, freed: total);
        }

        return Finish("done", freed: total);
    }

    // every change and new file, whatever the git settings of the user hide
    private static ProcessResult Status(string cwd) =>
        Git(cwd, "status", "--porcelain", "--untracked-files=all", "--ignore-submodules=none");

    private static string StashTop(string cwd) => Git(cwd, "rev-parse", "-q", "--verify", "refs/stash").Stdout.Trim();

    private static void WriteDeleting(string output, JsonObject result)
    {
        var deleting = (JsonObject)result.DeepClone();
        deleting["status"] = "deleting";
        PyJson.Write(output, deleting);
    }

    // (st.stderr or st.stdout).strip()[:300]
    private static string Head(ProcessResult p)
    {
        var text = (p.Stderr.Length > 0 ? p.Stderr : p.Stdout).Trim();
        return text.Length > 300 ? text[..300] : text;
    }

    private static ProcessResult Git(string cwd, params string[] args)
    {
        try
        {
            return ProcessRunner.Start(["git", .. args], cwd, 300);
        }
        catch (Exception e) when (e is FileNotFoundException or RunTimeoutException)
        {
            return new ProcessResult(["git", .. args], 1, string.Empty, e.Message);
        }
    }

    // [str(c) for c in cfg.get(key) or [] if str(c).strip()]
    private static List<string> Commands(JsonObject cfg, string key) =>
        [.. (Py.Or(cfg[key], null) as JsonArray ?? []).Select(Py.Str).Where(c => c.Trim().Length > 0)];

    // dict(os.environ if env is None else env): the names of the variables do not count their case on Windows
    private static Dictionary<string, string> Environ(IReadOnlyDictionary<string, string>? env)
    {
        var result = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (env is not null)
        {
            foreach (var (key, value) in env)
            {
                result[key] = value;
            }

            return result;
        }

        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            result[(string)e.Key] = (string?)e.Value ?? string.Empty;
        }

        return result;
    }

    // dict.update: a key that is there keeps its place
    private static void Update(JsonObject target, JsonObject values)
    {
        foreach (var (key, value) in values)
        {
            target[key] = value?.DeepClone();
        }
    }

    private static void Print(TextWriter stdout, string line)
    {
        stdout.WriteLine(line);
        stdout.Flush();
    }

    // shutil.which(name, path=path): the program in the given PATH
    private static string? WhichIn(string name, string? path)
    {
        var exts = (Environment.GetEnvironmentVariable("PATHEXT") is { Length: > 0 } pathext ? pathext : ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);
        var names = exts.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) ? [name] : exts.Select(e => name + e).ToArray();
        foreach (var dir in (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var candidate in names)
            {
                var full = Path.Combine(dir, candidate);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }
}
