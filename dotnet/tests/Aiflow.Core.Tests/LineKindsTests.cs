using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Core.Tests;

public sealed class LineKindsTests
{
    [Theory]
    [InlineData("src/App/Program.cs", "code")]
    [InlineData("src/App/Latest.cs", "code")]
    [InlineData("src/contest/index.ts", "code")]
    [InlineData(".github/workflows/ci.yml", "code")]
    [InlineData("tests/App/data.json", "tests")]
    [InlineData("src/Acme.Api.Tests/Fixture.cs", "tests")]
    [InlineData("src/Acme.Testing/Fake.cs", "tests")]
    [InlineData("src\\__tests__\\a.ts", "tests")]
    [InlineData("panel/src/cart.test.ts", "tests")]
    [InlineData("panel/src/cart.spec.tsx", "tests")]
    [InlineData("src/App/CartTests.cs", "tests")]
    [InlineData("src/App/APITests.cs", "tests")]
    [InlineData("src/App/Cart.Tests.cs", "tests")]
    [InlineData("app/test_cart.py", "tests")]
    [InlineData("pkg/cart_test.go", "tests")]
    [InlineData("README", "docs")]
    [InlineData("LICENSE.txt", "docs")]
    [InlineData("guide/start.mdx", "docs")]
    [InlineData("docs/conf.py", "docs")]
    [InlineData("src/docs.ts", "code")]
    [InlineData("package-lock.json", "other")]
    [InlineData("web/yarn.lock", "other")]
    [InlineData("src/Model.g.cs", "other")]
    [InlineData("web/app.min.js", "other")]
    [InlineData("web/logo.svg", "other")]
    public void AKindComesFromThePath(string path, string kind) => Assert.Equal(kind, LineKinds.Of(path));

    [Theory]
    [InlineData("tests/__snapshots__/a.snap", "other")] // a snapshot of a test is not written by hand
    [InlineData("docs/logo.png", "other")]
    [InlineData("tests/README.md", "tests")]
    [InlineData("vendor/lib/readme.md", "other")]
    public void TheFirstRuleWins(string path, string kind) => Assert.Equal(kind, LineKinds.Of(path));

    private static long Added(JsonObject kinds, string kind) => JsonRead.Int(kinds[kind]!["added"])!.Value;

    [Fact]
    public void WhatTheFileListDoesNotCoverIsOther()
    {
        var kinds = LineKinds.Split([new("a.cs", 10, 1), new("b.cs", 5, 2), new("a.test.ts", 7, 0), new("yarn.lock", 100, 50)], 130, 60);
        Assert.Equal([15, 7, 0, 108], LineKinds.All.Select(k => Added(kinds, k)));
        Assert.Equal(57, JsonRead.Int(kinds["other"]!["deleted"]));
    }

    [Fact]
    public void AListWithMoreThanTheTotalTakesNothingAway()
    {
        var kinds = LineKinds.Split([new("a.cs", 10, 5)], 4, 0);
        Assert.Equal([10, 0, 0, 0], LineKinds.All.Select(k => Added(kinds, k)));
    }

    private static string Block(long code, long other = 0) => LineKinds.Block(LineKinds.Split([new("a.cs", code, 3), new("yarn.lock", other, 0)], 0, 0));

    [Fact]
    public void OtherIsShownOnlyWhenThereIsSome()
    {
        Assert.Equal("<!-- aiflow:lines -->\n**Lines added:** 4 code · 0 tests · 0 docs (3 removed)\n<!-- /aiflow:lines -->", Block(4));
        Assert.Contains("0 docs · 1204 other (3 removed)", Block(4, 1204), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<!-- ai-plan v1 -->\n## Goal\n\n## Release notes\n- CLI: faster")]
    [InlineData("<!-- ai-plan v1 -->\r\n## Goal\r\n\r\n## Release notes\r\n- CLI: faster\r\n")]
    public void TheBlockGoesFirstAndIsReplacedInPlace(string body)
    {
        var first = LineKinds.WithBlock(body, Block(4));
        Assert.Equal(Block(4) + "\n\n" + body, first);
        Assert.Equal(Block(9) + "\n\n" + body, LineKinds.WithBlock(first, Block(9)));
        Assert.Equal(first, LineKinds.WithBlock(first, Block(4)));
    }

    [Fact]
    public void ABlockThatAPersonMovedOrGitHubSavedWithItsLineEndsIsStillFound()
    {
        var body = "Look here first\r\n\r\n" + Block(4).Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n\r\nText";
        Assert.Equal("Look here first\r\n\r\n" + Block(9) + "\r\n\r\nText", LineKinds.WithBlock(body, Block(9)));
    }

    [Fact]
    public void AnExampleOfTheBlockInACodeFenceIsNotTheBlock()
    {
        var body = "## Plan\n```\n" + Block(1) + "\n```\nmore";
        var first = LineKinds.WithBlock(body, Block(4));
        Assert.Equal(Block(4) + "\n\n" + body, first);
        Assert.Equal(Block(5) + "\n\n" + body, LineKinds.WithBlock(first, Block(5)));
    }

    [Fact]
    public void AnEmptyDescriptionGetsOnlyTheBlock() => Assert.Equal(Block(4), LineKinds.WithBlock(string.Empty, Block(4)));
}
