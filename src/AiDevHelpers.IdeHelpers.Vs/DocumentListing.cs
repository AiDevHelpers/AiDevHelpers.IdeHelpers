using System.Collections;
using EnvDTE;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>Picks the file documents out of the IDE's open-item collection.</summary>
internal static class DocumentListing
{
    /// <summary>
    /// The open items that are file documents. Other open items (tool windows, start page) are skipped: casting
    /// them to Document fails with E_NOINTERFACE, which stopped the whole list.
    /// </summary>
    public static IEnumerable<Document> Documents(IEnumerable items) => items.OfType<Document>();
}
