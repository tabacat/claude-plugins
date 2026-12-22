using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary>The write fence: a task session writes only inside its worktree and the temp folders (<c>test_write_fence.py</c>).</summary>
public sealed class WriteFenceTests : HookCase
{
    private readonly string _root;
    private readonly string _outside;

    public WriteFenceTests()
    {
        _root = Path.GetFullPath(Path.Combine(Tmp, "aiflow-fence", "repo", ".claude", "worktrees", "a"));
        _outside = Path.GetFullPath(Path.Combine(_root, "..", "..", "..", "..", "elsewhere.txt"));
    }

    private string Wt => Path.Combine(Root, ".claude", "worktrees", "a");

    [Fact]
    public void ClimbingOutOfTheWorktreeWithDotsIsRefused()
    {
        // so it was: Write with <worktree>\..\..\…\tmp\placeholder created C:\tmp\placeholder
        var climb = Path.Combine([_root, .. Enumerable.Repeat("..", 12), "tmp", "placeholder"]);
        Assert.NotNull(Write(climb));
        Assert.NotNull(Write(_outside, "Edit"));
        Assert.NotNull(Write(_outside, "NotebookEdit"));
    }

    [Fact]
    public void TheWorktreeAndTempFoldersAreFine()
    {
        Assert.Null(Write(Path.Combine(_root, "src", "a.cs")));
        Assert.Null(Write("src/a.cs"));
        Assert.Null(Write(Path.Combine(Elsewhere, "pr-body.md")));
        Assert.Null(Write(Path.Combine(Env.ClaudeDir, "jobs", "fb0b3669", "tmp", "pr-body.md")));
        Assert.Null(Write(Path.Combine(Env.ClaudeDir, "plans", "p.md")));
        Assert.NotNull(Write(Path.Combine(Env.ClaudeDir, "settings.json"))); // the Claude folder itself is not
    }

    [Fact]
    public void WithoutClaudeConfigDirTheClaudeFolderOfTheHomeCounts()
    {
        var old = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);
        try
        {
            Assert.Null(Write(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "jobs", "fb0b3669", "tmp", "pr-body.md")));
            Assert.NotNull(Write(Path.Combine(Env.ClaudeDir, "jobs", "x.md")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", old);
        }
    }

    [Fact]
    public void ASiblingFolderWithTheSamePrefixIsOutside() =>
        Assert.NotNull(Write(Path.Combine(_root + "-other", "x.txt")));

    [Fact]
    public void BashWritesOutsideAreRefused()
    {
        var output = _outside.Replace('\\', '/');
        var dir = Path.GetDirectoryName(_outside)!.Replace('\\', '/');
        foreach (var cmd in new[]
        {
            $"echo x > {output}", $"echo x >>{output}", $"rm -f {output}", $"cp a.txt {output}", $"mkdir -p {output}",
            $"cat a | tee {output}", $"sed -i 's/a/b/' {output}", $"cd {dir} && touch x", "touch ../../../../../../../../x",
            $"dd if=a of={output}", $"timeout 5m cp a {output}", $"X=1 rm {output}", $"chmod 755 {output}",
        })
        {
            Assert.True(Bash(cmd) is not null, cmd);
        }
    }

    [Fact]
    public void BashInsideTempAndReadsAreFine()
    {
        var output = _outside.Replace('\\', '/');
        var commands = new List<string>
        {
            "echo x > build.log 2>&1", "dotnet build > \"$CLAUDE_JOB_DIR/tmp/build.log\" 2>&1", "echo x > /dev/null",
            "rm -rf bin obj", $"cat {output}", $"grep -n foo {output}", "git commit -m 'a > b'",
            "cat <<'EOF' > notes.md\nrm /etc/x\nEOF", "cp $SRC $DST", "chmod +x scripts/run.sh", "ls 2>&1 | head",
            "rm 'unclosed", $"echo x > {Elsewhere.Replace('\\', '/')}/a.txt", "echo x > ${TEMP}/a.txt",
        };
        if (OperatingSystem.IsWindows())
        {
            commands.Add("echo x > /tmp/a.txt"); // /tmp of Git Bash is the temp folder; elsewhere a real path
        }

        foreach (var cmd in commands)
        {
            Assert.True(Bash(cmd) is null, cmd);
        }
    }

    [Fact]
    public void ParenthesesInOperatorsOpenAndCloseSubshells()
    {
        var dir = Path.GetDirectoryName(_outside)!.Replace('\\', '/');
        // the cd of a subshell ends at its `)`, also inside `);` and `))`; inside it, it counts
        Assert.Null(Bash($"(cd {dir});touch x"));
        Assert.Null(Bash($"((cd {dir}));touch x"));
        Assert.Null(Bash($"((ls); (cd {dir}))&&touch x"));
        Assert.NotNull(Bash($"(ls);((cd {dir}; touch x))"));
        Assert.NotNull(Bash($"cd {dir}&&((touch x))"));
    }

    [Fact]
    public void TheWholeFirstLineOfAHeredocIsChecked()
    {
        var output = _outside.Replace('\\', '/');
        foreach (var cmd in new[]
        {
            $"cat <<'EOF' > {output}\ntext\nEOF", $"cat <<EOF >> {output}\ntext\nEOF", $"cat <<'EOF' | tee {output}\ntext\nEOF",
            $"cat <<A <<B > {output}\none\nA\ntwo\nB", $"cat <<-END-X > {output}\n\ttext\n\tEND-X",
            $"cat <<\\EOF\ntext\nEOF\nrm {output}", $"grep x <<< word; rm {output}", $"cat <<EOF\nrm {output}",
            $"echo '<<EOF'\nrm {output}\nEOF", $"ls # <<EOF\nrm {output}\nEOF", $"echo $((1<<n))\nrm {output}\nn",
        })
        {
            Assert.True(Bash(cmd) is not null, cmd);
        }

        foreach (var cmd in new[]
        {
            "cat <<'EOF' > notes.md\ntext\nEOF", $"cat <<A <<B\nrm {output}\nA\nrm {output}\nB",
            $"cat <<\"E F\"\nrm {output}\nE F\nls", $"cat <<EOF\r\nrm {output}\r\nEOF\r\nls",
            $"git commit -m \"$(cat <<'EOF'\nit's a \"note\" > {output}\nEOF\n)\"",
        })
        {
            Assert.True(Bash(cmd) is null, cmd);
        }
    }

    [Fact]
    public void ACommentStartsAfterAnyEndOfAWord()
    {
        var output = _outside.Replace('\\', '/');
        foreach (var cmd in new[]
        {
            $"(ls)# <<EOF\nrm {output}\nEOF", $"((n++))# <<EOF\nrm {output}\nEOF", $"ls;# <<EOF\nrm {output}\nEOF",
            $"ls <# <<EOF\nrm {output}\nEOF", $"ls ># <<EOF\nrm {output}\nEOF",
        })
        {
            Assert.True(Bash(cmd) is not null, cmd);
        }

        // here `#` is a part of a word, and the heredoc after it is one
        foreach (var cmd in new[]
        {
            $"echo $(ls)# <<EOF\nrm {output}\nEOF", $"echo \\)# <<EOF\nrm {output}\nEOF",
            $"echo $((1))# <<EOF\nrm {output}\nEOF",
        })
        {
            Assert.True(Bash(cmd) is null, cmd);
        }
    }

    [Fact]
    public void ADirectoryChangeInParenthesesEndsWithThem()
    {
        var output = _outside.Replace('\\', '/');
        var dir = Path.GetDirectoryName(_outside)!.Replace('\\', '/');
        foreach (var cmd in new[]
        {
            $"(cd {dir} && ls); touch x", $"(cd {dir}) && touch x", $"x=$(cd {dir} && pwd); touch x", "ls); touch x",
        })
        {
            Assert.True(Bash(cmd) is null, cmd);
        }

        foreach (var cmd in new[]
        {
            $"(cd src && ls); rm {output}", $"(cd {dir} && touch x)", $"(ls);rm {output}", $"ls&&(rm {output})",
            $"cd {dir}; (cd src); touch ../x",
        })
        {
            Assert.True(Bash(cmd) is not null, cmd);
        }
    }

    [Fact]
    public void PowerShellWritesAreCheckedToo()
    {
        GuardOfTheWorktree();
        var file = Path.Combine(Root, "README.md");
        var dir = Root;
        JsonObject? Shell(string command) => Hook("search-guard", Payload("PowerShell", new JsonObject { ["command"] = command }));

        foreach (var cmd in new[]
        {
            $"echo x > {file}", $"'x' *> '{file}'", $"Set-Content -Path {file} -Value x", $"set-content '{file}' 'x'",
            $"Get-Content a | Out-File -FilePath:{file}", $"ac {file} x", $"New-Item -ItemType File -Force {file}",
            $"Remove-Item -Recurse -Force {file}", $"del a.txt, {file}", $"Move-Item a.txt {file}", $"mv {file} a.txt",
            $"Copy-Item -Path a.txt -Destination {file}", $"cpi a.txt {file}", $"Rename-Item {file} b.md",
            $"Get-Content a | Tee-Object {file}", $"Set-Location {dir}; Set-Content README.md x",
            $"Push-Location -Path {dir}; ri README.md", $"(Set-Location {dir}); ni x.txt",
            $"if ($true) {{ Clear-Content {file} }}", $"mkdir {Path.Combine(dir, "new")}",
        })
        {
            Assert.True(Shell(cmd) is not null, cmd);
        }

        foreach (var cmd in new[]
        {
            "Set-Content out.txt x", $"Set-Content -Path a.txt -Value '{file}'", $"Set-Content -Path a.txt '{file}'",
            $"Copy-Item {file} a.txt", $"Copy-Item -Path {file} -Destination .\\a.txt", $"Get-Content {file}",
            "'x' > $env:TEMP\\a.txt", "Set-Content $env:TEMP\\a.txt x", "Remove-Item -Recurse .\\bin, .\\obj",
            $"Push-Location {dir}; Pop-Location; ni x.txt", "New-Item -ItemType Directory -Path sub 2>$null",
        })
        {
            Assert.True(Shell(cmd) is null, cmd);
        }

        // the names of PowerShell do not count in Bash
        Assert.Null(WriteFence.Offending("Bash", new JsonObject { ["command"] = $"sc {file.Replace('\\', '/')}" }, Wt, Wt));
    }

    [Fact]
    public void ReasonNamesThePathAndTheWorktree()
    {
        var why = WriteFence.Reason(_outside, _root);
        Assert.Contains($"`{_outside}` is outside it", why);
        Assert.Contains($"Write inside {_root}.", why);
        Assert.Contains("$CLAUDE_JOB_DIR/tmp", why);
    }

    [Fact]
    public void TaskSessionAndItsSubagentsCannotWriteOutside()
    {
        GuardOfTheWorktree();
        foreach (var agent in new[] { false, true })
        {
            var payload = Payload("Write", new JsonObject { ["file_path"] = Path.Combine(Root, "README.md"), ["content"] = "x" });
            if (agent)
            {
                payload["agent_id"] = "sub1";
            }

            var output = Specific(Hook("search-guard", payload));
            Assert.Equal("PreToolUse", JsonRead.Str(output["hookEventName"]));
            Assert.Equal("deny", JsonRead.Str(output["permissionDecision"]));
            Assert.Contains("README.md", JsonRead.Str(output["permissionDecisionReason"]));
        }

        Assert.Null(Hook("search-guard", Payload("Write", new JsonObject { ["file_path"] = Path.Combine(Wt, "README.md"), ["content"] = "x" })));
        Assert.NotNull(Hook("search-guard", Payload("Bash", new JsonObject { ["command"] = $"rm {Path.Combine(Root, "README.md").Replace('\\', '/')}" })));
        Assert.Null(Hook("search-guard", Payload("Bash", new JsonObject { ["command"] = "rm README.md" }))); // cwd is the worktree
    }

    [Fact]
    public void OtherSessionsAreNotFenced()
    {
        GuardOfTheWorktree();
        var payload = Payload("Write", new JsonObject { ["file_path"] = Path.Combine(Root, "README.md") });
        payload["session_id"] = "ffffffff-0000-4000-8000-000000000000";
        Assert.Null(Hook("search-guard", payload));
    }

    [Fact]
    public void AfterTheCallTheFenceIsSilent()
    {
        GuardOfTheWorktree();
        var payload = Payload("Write", new JsonObject { ["file_path"] = Path.Combine(Root, "README.md") });
        payload["hook_event_name"] = "PostToolUse";
        Assert.Null(Hook("search-guard", payload));
    }

    [Fact]
    public void EveryTaskSessionIsListedWithItsWorktreeEvenWithTheSearchGuardOff()
    {
        SetConfig(new JsonObject { ["search_guard"] = "off" });
        const string sid = "1a24845c-704c-4d4d-b326-19b4e636e3d2";
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(new JsonObject { ["id"] = "s1", ["session_id"] = sid, ["cwd"] = Wt }),
            },
        });
        Tick();
        var info = (JsonObject)AiflowJson.Read(Path.Combine(Home, "guard", $"{sid}.json"))!;
        Assert.Equal((Wt, "off"), (JsonRead.Str(info["root"]), JsonRead.Str(info["mode"])));
    }

    [Fact]
    public void AnAttachedFolderWithWriteAccessIsAnExtraRoot()
    {
        var design = Path.Combine(Tmp, "aiflow-fence", "design");
        Assert.Null(WriteFence.Offending("Write", new JsonObject { ["file_path"] = Path.Combine(design, "a.md") }, _root, _root, [design]));
        Assert.Null(WriteFence.Offending("Bash", new JsonObject { ["command"] = $"rm {Path.Combine(design, "a.md").Replace('\\', '/')}" },
            _root, _root, [design]));
        Assert.NotNull(WriteFence.Offending("Write", new JsonObject { ["file_path"] = Path.Combine(design + "-other", "a.md") }, _root, _root,
            [design]));
        Assert.NotNull(Write(Path.Combine(design, "a.md"))); // without the extra root it is outside
    }

    [Fact]
    public void TheGuardFileGivesOnlyTheWriteFoldersOfTheRole()
    {
        var write = Path.Combine(Tmp, "aiflow-fence", "design");
        var read = Path.Combine(Tmp, "aiflow-fence", "specs");
        var planner = Path.Combine(Tmp, "aiflow-fence", "plans");
        foreach (var dir in new[] { write, read, planner })
        {
            Directory.CreateDirectory(dir);
        }

        SetConfig(new JsonObject
        {
            ["folders"] = new JsonArray(
                new JsonObject { ["path"] = write, ["label"] = "UI", ["access"] = "write", ["roles"] = new JsonArray("worker") },
                new JsonObject { ["path"] = read, ["label"] = "Specs", ["roles"] = new JsonArray("worker") },
                new JsonObject { ["path"] = planner, ["label"] = "Plans", ["access"] = "write", ["roles"] = new JsonArray("planner") }),
        });
        const string sid = "1a24845c-704c-4d4d-b326-19b4e636e3d2";
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(new JsonObject { ["id"] = "s1", ["session_id"] = sid, ["cwd"] = Wt }),
            },
        });
        Tick();
        var info = (JsonObject)AiflowJson.Read(Path.Combine(Home, "guard", $"{sid}.json"))!;
        Assert.Equal([write], info["write_roots"]!.AsArray().Select(x => JsonRead.Str(x)));

        // the hook lets the session write there, and only there
        var payload = Payload("Write", new JsonObject { ["file_path"] = Path.Combine(write, "a.md"), ["content"] = "x" });
        payload["session_id"] = sid;
        Assert.Null(Hook("search-guard", payload));
        payload["tool_input"] = new JsonObject { ["file_path"] = Path.Combine(read, "a.md"), ["content"] = "x" };
        Assert.NotNull(Hook("search-guard", payload));
    }

    [Fact]
    public void TheLaunchWindowOfTheSessionEntryIsListedInTheGuard()
    {
        const string withWindow = "2a24845c-704c-4d4d-b326-19b4e636e3d2";
        const string without = "3a24845c-704c-4d4d-b326-19b4e636e3d2";
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(new JsonObject { ["id"] = "s1", ["session_id"] = withWindow, ["cwd"] = Wt, ["window"] = 220_000 }),
            },
        });
        Add("b", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(new JsonObject { ["id"] = "s2", ["session_id"] = without, ["cwd"] = Wt }),
            },
        });
        Tick();
        var first = (JsonObject)AiflowJson.Read(Path.Combine(Home, "guard", $"{withWindow}.json"))!;
        var second = (JsonObject)AiflowJson.Read(Path.Combine(Home, "guard", $"{without}.json"))!;
        Assert.Equal(220_000, JsonRead.Int(first["window"]));
        Assert.False(second.ContainsKey("window"));
    }

    private string? Write(string path, string tool = "Write") =>
        WriteFence.Offending(tool, new JsonObject { [WriteFence.WriteTools[tool]] = path }, _root, _root);

    private string? Bash(string command) => WriteFence.Offending("Bash", new JsonObject { ["command"] = command }, _root, _root);

    private void GuardOfTheWorktree() => Guard(new JsonObject
    {
        ["project"] = Root,
        ["task"] = "a",
        ["role"] = "worker",
        ["mode"] = "off",
        ["explorer"] = "project",
        ["root"] = Wt,
    });

    private JsonObject Payload(string tool, JsonObject input) => new()
    {
        ["session_id"] = SessionId,
        ["hook_event_name"] = "PreToolUse",
        ["tool_name"] = tool,
        ["tool_input"] = input,
        ["cwd"] = Wt,
    };
}
