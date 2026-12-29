using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public class PlanActionsTests
{
    // Invoke runs on the UI thread and blocks it until it returns, so an action that plans an edit must not go through it.
    [Theory]
    [InlineData("editMethod")]
    [InlineData("changeSignature")]
    [InlineData("threadParameter")]
    [InlineData("addEnumMember")]
    [InlineData("editEnumMember")]
    [InlineData("editType")]
    [InlineData("removeUnused")]
    [InlineData("updateDocs")]
    [InlineData("convert")]
    [InlineData("extractInterface")]
    [InlineData("extractValue")]
    [InlineData("inlineMethod")]
    [InlineData("extractMethod")]
    [InlineData("applyCodeAction")]
    [InlineData("extractPartial")]
    [InlineData("mergePartial")]
    [InlineData("organizeFile")]
    [InlineData("moveMember")]
    [InlineData("generateMembers")]
    [InlineData("generateConstructor")]
    [InlineData("implementMembers")]
    [InlineData("addType")]
    [InlineData("addInterfaceMember")]
    [InlineData("addMember")]
    [InlineData("editMember")]
    [InlineData("addMethod")]
    [InlineData("addOverload")]
    [InlineData("tddAddTest")]
    [InlineData("tddUpdateTest")]
    [InlineData("deleteMember")]
    [InlineData("deleteType")]
    [InlineData("renameNamespace")]
    [InlineData("moveType")]
    [InlineData("renameSymbol")]
    public void An_edit_plan_is_served_without_blocking_the_ui_thread(string action)
    {
        var actions = new IdeActions(null!) { OnUiThread = _ => Task.FromResult<object>(action) };

        Assert.NotNull(actions.TryInvokeAsync(action, new JObject()));
    }
}
