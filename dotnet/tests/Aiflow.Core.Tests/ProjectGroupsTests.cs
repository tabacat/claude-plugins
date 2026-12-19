using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Core.Tests;

public sealed class ProjectGroupsTests
{
    private static readonly string[] Projects = ["p1", "p2", "p3", "p4", "p5"];

    private static bool Known(string key) => Projects.Contains(key);

    private static ProjectGroup G(string id, string name, params string[] keys) => new(id, name, keys, false);

    private static JsonObject Op(string op, params (string Name, JsonNode? Value)[] fields)
    {
        var body = new JsonObject { ["op"] = op };
        foreach (var (name, value) in fields)
        {
            body[name] = value;
        }

        return body;
    }

    private static IReadOnlyList<ProjectGroup> Done(ProjectGroups.Result r)
    {
        Assert.Null(r.Error);
        return r.Groups!;
    }

    private static string[][] Keys(IEnumerable<ProjectGroup> groups) => [.. groups.Select(g => g.Keys.ToArray())];

    [Fact]
    public void Normalize_drops_bad_entries_and_keeps_keys_of_unknown_projects()
    {
        var value = JsonNode.Parse("""
            [
              "text",
              {"id": "nope", "name": "x", "keys": ["a", "b"]},
              {"id": "g0000000A", "name": "x", "keys": ["a", "b"]},
              {"id": "g00000001", "name": "  Shop   api  ", "keys": ["offline-1", 5, "offline-1", "p1", ""], "collapsed": true},
              {"id": "g00000001", "name": "dup id", "keys": ["p2", "p3"]},
              {"id": "g00000002", "name": "Two", "keys": ["p2", "p3"], "collapsed": "yes"}
            ]
            """);

        var groups = ProjectGroups.Normalize(value);

        Assert.Equal([["offline-1", "p1"], ["p2", "p3"]], Keys(groups));
        Assert.Equal(("Shop api", true), (groups[0].Name, groups[0].Collapsed));
        Assert.False(groups[1].Collapsed);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("\"x\"")]
    [InlineData("[1, null, []]")]
    public void Normalize_never_fails_on_bad_data(string json) => Assert.Empty(ProjectGroups.Normalize(JsonNode.Parse(json)));

    [Fact]
    public void A_key_in_two_groups_stays_in_the_first_and_a_small_group_dissolves()
    {
        var value = JsonNode.Parse("""
            [
              {"id": "g00000001", "name": "A", "keys": ["p1", "p2"]},
              {"id": "g00000002", "name": "B", "keys": ["p2", "p3", "p4"]},
              {"id": "g00000003", "name": "C", "keys": ["p4", "p1"]}
            ]
            """);

        Assert.Equal([["p1", "p2"], ["p3", "p4"]], Keys(ProjectGroups.Normalize(value)));
    }

    [Fact]
    public void A_group_of_one_key_takes_it_before_the_next_group()
    {
        var value = JsonNode.Parse("""
            [
              {"id": "g00000001", "name": "A", "keys": ["p1"]},
              {"id": "g00000002", "name": "B", "keys": ["p1", "p2"]}
            ]
            """);

        Assert.Empty(ProjectGroups.Normalize(value));
    }

    [Fact]
    public void A_missing_name_becomes_the_default_one_that_skips_used_numbers_in_both_languages()
    {
        var value = JsonNode.Parse("""
            [
              {"id": "g00000001", "name": "Group 1", "keys": ["p1", "p2"]},
              {"id": "g00000002", "keys": ["p3", "p4"]},
              {"id": "g00000003", "name": "Группа 2", "keys": ["p5", "p6"]}
            ]
            """);

        var groups = ProjectGroups.Normalize(value);

        Assert.Matches("^(Группа|Group) 3$", groups[1].Name);
    }

    [Fact]
    public void Normalize_cuts_a_long_name_to_the_limit()
    {
        var value = JsonNode.Parse($$"""[{"id": "g00000001", "name": "{{new string('n', 100)}}", "keys": ["p1", "p2"]}]""");

        Assert.Equal(ProjectGroups.MaxName, ProjectGroups.Normalize(value)[0].Name.Length);
    }

    [Fact]
    public void Join_of_two_free_projects_makes_a_group_with_the_default_name_at_the_end()
    {
        var start = new[] { G("g00000001", "Группа 1", "p1", "p2") };

        var groups = Done(ProjectGroups.Apply(start, Op("join", ("key", "p3"), ("target", "p4")), Known));

        Assert.Equal([["p1", "p2"], ["p4", "p3"]], Keys(groups));
        Assert.Matches("^(Группа|Group) 2$", groups[1].Name);
        Assert.False(groups[1].Collapsed);
        Assert.Matches("^g[0-9a-f]{8}$", groups[1].Id);
    }

    [Fact]
    public void Join_to_a_group_or_to_a_project_of_a_group_appends_the_key()
    {
        var start = new[] { G("g00000001", "A", "p1", "p2"), G("g00000002", "B", "p3", "p4") };

        var byId = Done(ProjectGroups.Apply(start, Op("join", ("key", "p5"), ("target", "g00000001")), Known));
        var byKey = Done(ProjectGroups.Apply(start, Op("join", ("key", "p5"), ("target", "p3")), Known));

        Assert.Equal([["p1", "p2", "p5"], ["p3", "p4"]], Keys(byId));
        Assert.Equal([["p1", "p2"], ["p3", "p4", "p5"]], Keys(byKey));
    }

    [Fact]
    public void Join_moves_a_project_between_groups_and_dissolves_the_old_one()
    {
        var start = new[] { G("g00000001", "A", "p1", "p2"), G("g00000002", "B", "p3", "p4") };

        var groups = Done(ProjectGroups.Apply(start, Op("join", ("key", "p1"), ("target", "g00000002")), Known));

        Assert.Equal([["p3", "p4", "p1"]], Keys(groups));
        Assert.Equal("g00000002", groups[0].Id);
    }

    [Theory]
    [InlineData("g00000001")]
    [InlineData("p2")]
    public void Join_into_its_own_group_changes_nothing(string target)
    {
        var start = new[] { new ProjectGroup("g00000001", "Mine", ["p1", "p2"], Collapsed: true), G("g00000002", "B", "p3", "p4") };

        var groups = Done(ProjectGroups.Apply(start, Op("join", ("key", "p1"), ("target", target)), Known));

        Assert.Equal(start, groups);
    }

    [Fact]
    public void Leave_takes_the_project_out_and_dissolves_a_group_of_one()
    {
        var start = new[] { G("g00000001", "A", "p1", "p2", "p3"), G("g00000002", "B", "p4", "p5") };

        var one = Done(ProjectGroups.Apply(start, Op("leave", ("key", "p3")), Known));
        var dissolved = Done(ProjectGroups.Apply(start, Op("leave", ("key", "p4")), Known));
        var free = Done(ProjectGroups.Apply([G("g00000001", "A", "p1", "p2")], Op("leave", ("key", "p3")), Known));

        Assert.Equal([["p1", "p2"], ["p4", "p5"]], Keys(one));
        Assert.Equal([["p1", "p2", "p3"]], Keys(dissolved));
        Assert.Equal([["p1", "p2"]], Keys(free));
    }

    [Fact]
    public void Rename_trims_to_one_line_and_refuses_an_empty_or_long_name()
    {
        var start = new[] { G("g00000001", "A", "p1", "p2") };

        var renamed = Done(ProjectGroups.Apply(start, Op("rename", ("id", "g00000001"), ("value", "  My \n shop ")), Known));

        Assert.Equal("My shop", renamed[0].Name);
        foreach (var bad in new[] { "", "   ", new string('x', ProjectGroups.MaxName + 1) })
        {
            Assert.NotNull(ProjectGroups.Apply(start, Op("rename", ("id", "g00000001"), ("value", bad)), Known).Error);
        }

        Assert.Equal(60, Done(ProjectGroups.Apply(start, Op("rename", ("id", "g00000001"), ("value", new string('x', 60))), Known))[0].Name.Length);
        Assert.NotNull(ProjectGroups.Apply(start, Op("rename", ("id", "g00000001"), ("value", 5)), Known).Error);
    }

    [Fact]
    public void Collapse_takes_only_a_bool()
    {
        var start = new[] { G("g00000001", "A", "p1", "p2") };

        Assert.True(Done(ProjectGroups.Apply(start, Op("collapse", ("id", "g00000001"), ("value", true)), Known))[0].Collapsed);
        Assert.NotNull(ProjectGroups.Apply(start, Op("collapse", ("id", "g00000001"), ("value", 1)), Known).Error);
        Assert.NotNull(ProjectGroups.Apply(start, Op("collapse", ("id", "g00000001"), ("value", "true")), Known).Error);
        Assert.NotNull(ProjectGroups.Apply(start, Op("collapse", ("id", "g00000001"), ("value", null)), Known).Error);
    }

    [Theory]
    [InlineData("join", "p1", "p1")] // itself
    [InlineData("join", "p1", "nobody")] // unknown target
    [InlineData("join", "nobody", "p2")] // unknown key
    [InlineData("join", "p1", null)] // missing target
    [InlineData("leave", "nobody", null)] // unknown key
    [InlineData("leave", null, null)] // missing key
    [InlineData("swap", "p1", "p2")] // unknown op
    public void A_bad_request_is_an_error_and_gives_no_groups(string op, string? key, string? target)
    {
        var start = new[] { G("g00000001", "A", "p3", "p4") };
        var body = Op(op, ("key", key), ("target", target));

        var result = ProjectGroups.Apply(start, body, Known);

        Assert.Null(result.Groups);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void Unknown_group_id_is_an_error()
    {
        var start = new[] { G("g00000001", "A", "p1", "p2") };

        Assert.NotNull(ProjectGroups.Apply(start, Op("rename", ("id", "g99999999"), ("value", "x")), Known).Error);
        Assert.NotNull(ProjectGroups.Apply(start, Op("collapse", ("id", "g99999999"), ("value", true)), Known).Error);
    }

    [Fact]
    public void Visible_cuts_to_known_keys_and_hides_a_group_left_with_one()
    {
        var groups = new[] { G("g00000001", "A", "p1", "p2", "gone"), G("g00000002", "B", "p3", "gone2") };

        var visible = ProjectGroups.Visible(groups, Known);

        Assert.Equal([["p1", "p2"]], Keys(visible));
    }
}
