using AiDevHelpers.IdeHelpers.Vs;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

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
