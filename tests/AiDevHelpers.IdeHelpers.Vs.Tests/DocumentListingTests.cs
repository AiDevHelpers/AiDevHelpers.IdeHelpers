using AiDevHelpers.IdeHelpers.Vs;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public sealed class ProjectRulesTests
{
    [Fact]
    public void TargetFramework_IsReadAsTheMoniker()
    {
        // The DTE TargetFramework property is a packed version number such as 720896.
        Assert.Equal("TargetFrameworkMoniker", IdeActions.PropertyToRead("TargetFramework"));
        Assert.Equal("OutputType", IdeActions.PropertyToRead("OutputType"));
    }

    [Fact]
    public void PropertyText_GivesNullForAnEmptyValue()
    {
        Assert.Null(IdeActions.PropertyText(""));
        Assert.Null(IdeActions.PropertyText(null));
        Assert.Equal("1", IdeActions.PropertyText(1));
    }

    [Fact]
    public void RequireNotInProject_RefusesAFileThatIsAlreadyThere()
    {
        var error = Assert.Throws<System.ArgumentException>(() => IdeActions.RequireNotInProject(true, @"C:\a.cs", "App"));

        Assert.Contains(@"C:\a.cs", error.Message);
        IdeActions.RequireNotInProject(false, @"C:\a.cs", "App");
    }
}

public sealed class DocumentListingTests
{
    [Fact]
    public void Documents_SkipsItemsThatAreNotDocuments()
    {
        // Open items that are not file documents (tool windows, start page) make the COM cast fail with E_NOINTERFACE.
        object[] items = [new object(), "not a document"];

        Assert.Empty(DocumentListing.Documents(items));
    }

    [Fact]
    public void Documents_SkipsNullItems()
    {
        object?[] items = [null];

        Assert.Empty(DocumentListing.Documents(items));
    }
}
