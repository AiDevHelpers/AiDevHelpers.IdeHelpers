using System;
using AiDevHelpers.IdeHelpers.Engines;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class RenameNamesTests
{
    [Theory]
    [InlineData("")]
    [InlineData("1abc")]
    [InlineData("a b")]
    [InlineData("A.B")]
    [InlineData("class")]
    [InlineData("@")]
    public void A_name_that_is_not_an_identifier_is_refused(string name) =>
        Assert.Throws<ArgumentException>(() => RenameNames.Require(name));

    [Theory]
    [InlineData("Total")]
    [InlineData("_total")]
    [InlineData("@class")]
    [InlineData("value")]
    public void An_identifier_is_accepted(string name) => RenameNames.Require(name);
}
